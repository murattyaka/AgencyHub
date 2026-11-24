using AgencyHub.Modules.Settings.Application;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.Modules.Settings.Domain;

namespace AgencyHub.UnitTests.Settings;

/// <summary>Parametric settings (ADR-048): catalog rules and how platform bounds, defaults and agency values combine.</summary>
public sealed class SettingsTests
{
    private static SettingDefinition Def(string key) => SettingsCatalog.Find(key)!;

    private static PlatformSettingOverride Override(string key, string? defaultValue = null, int? min = null, int? max = null)
    {
        var row = new PlatformSettingOverride(key);
        row.Set(defaultValue, min, max, DateTimeOffset.UtcNow, null);
        return row;
    }

    [Fact]
    public void Every_key_of_the_contract_is_in_the_catalog_exactly_once()
    {
        var contractKeys = typeof(SettingKeys).GetFields().Select(f => (string)f.GetRawConstantValue()!).Order().ToList();

        Assert.Equal(contractKeys, SettingsCatalog.All.Select(d => d.Key).Order());
        Assert.Equal(SettingsCatalog.All.Count, SettingsCatalog.All.Select(d => d.Key).Distinct().Count());
    }

    [Fact]
    public void Defaults_lie_inside_their_own_bounds_and_groups_exist()
    {
        foreach (var d in SettingsCatalog.All)
        {
            Assert.Contains(SettingsCatalog.Groups, g => g.Id == d.Group);
            if (d.Type == SettingType.Int)
            {
                Assert.InRange(int.Parse(d.Default, System.Globalization.CultureInfo.InvariantCulture), d.Min!.Value, d.Max!.Value);
            }

            if (d.Type == SettingType.Choice)
            {
                Assert.Contains(d.Options!, o => o.Value == d.Default);
            }
        }
    }

    [Theory]
    [InlineData(SettingKeys.FinanceRunHour, "9", null, "9")]
    [InlineData(SettingKeys.FinanceRunHour, "24", "0 ile 23", null)]
    [InlineData(SettingKeys.FinanceRunHour, "sabah", "tam sayı", null)]
    [InlineData(SettingKeys.FinanceRunHour, "", null, null)]
    [InlineData(SettingKeys.DefaultTheme, "light", null, "light")]
    [InlineData(SettingKeys.DefaultTheme, "mor", "listeden", null)]
    [InlineData(SettingKeys.AccentColor, "#2457e6", null, "#2457E6")]
    [InlineData(SettingKeys.AccentColor, "mavi", "#RRGGBB", null)]
    [InlineData(SettingKeys.AccentColor, "#12345", "#RRGGBB", null)]
    public void Values_are_validated_by_type_and_bounds(string key, string input, string? error, string? expected)
    {
        var d = Def(key);

        var message = SettingsCatalog.Normalize(d, input, d.Min ?? int.MinValue, d.Max ?? int.MaxValue, out var value);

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
    public void Nothing_set_means_the_code_default_and_no_explicit_value()
    {
        var r = SettingsResolver.Resolve(Def(SettingKeys.AutomationMaxRunsPerHour), null, null);

        Assert.Equal(("30", "30", false), (r.Default, r.Value, r.Explicit));
        Assert.Equal((1, 500), (r.Min, r.Max));
    }

    [Fact]
    public void A_platform_default_applies_until_the_agency_sets_its_own()
    {
        var d = Def(SettingKeys.AutomationMaxRunsPerHour);
        var platform = Override(d.Key, defaultValue: "50");

        var inherited = SettingsResolver.Resolve(d, platform, null);
        var own = SettingsResolver.Resolve(d, platform, "80");

        Assert.Equal(("50", "50", true, null), (inherited.Default, inherited.Value, inherited.Explicit, inherited.AgencyValue));
        Assert.Equal(("50", "80", true), (own.Default, own.Value, own.Explicit));
    }

    [Fact]
    public void Platform_bounds_tighten_the_range_and_clamp_stored_values()
    {
        var d = Def(SettingKeys.FormSubmissionRetentionDays); // code range 30–730
        var platform = Override(d.Key, min: 90, max: 365);

        var tooLong = SettingsResolver.Resolve(d, platform, "730");
        var tooShort = SettingsResolver.Resolve(d, platform, "30");
        var fine = SettingsResolver.Resolve(d, platform, "200");

        Assert.Equal((90, 365), (tooLong.Min, tooLong.Max));
        Assert.Equal("365", tooLong.Value);
        Assert.Equal("90", tooShort.Value);
        Assert.Equal("200", fine.Value);
    }

    [Fact]
    public void Platform_only_keys_ignore_agency_values()
    {
        var d = Def(SettingKeys.AutomationRunRetentionDays);

        var r = SettingsResolver.Resolve(d, Override(d.Key, defaultValue: "120"), "10");

        Assert.Equal(("120", null, true), (r.Value, r.AgencyValue, r.Explicit));
    }

    [Fact]
    public void Effective_settings_fall_back_when_a_key_is_absent_or_not_numeric()
    {
        var s = new EffectiveSettings(new Dictionary<string, string> { [SettingKeys.FinanceRunHour] = "10", [SettingKeys.AccentColor] = "#FFFFFF" });

        Assert.Equal(10, s.GetInt(SettingKeys.FinanceRunHour, 8));
        Assert.Equal(7, s.GetInt(SettingKeys.FinanceOverdueTaskDays, 7));
        Assert.Equal(8, s.GetInt(SettingKeys.AccentColor, 8));
        Assert.Equal(5, EffectiveSettings.Empty.GetInt("x", 5));
    }
}
