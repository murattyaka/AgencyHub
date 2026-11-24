using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Settings.Application;
using AgencyHub.Modules.Settings.Contracts;

namespace AgencyHub.UnitTests.Settings;

/// <summary>Saat dilimi ayarı (ADR-049): conversions, daylight saving and the schedules and reports that follow the zone.</summary>
public sealed class TimeZoneTests
{
    private static readonly TimeZoneInfo Istanbul = AgencyTimeZone.Resolve("Europe/Istanbul");
    private static readonly TimeZoneInfo NewYork = AgencyTimeZone.Resolve("America/New_York");
    private static readonly TimeZoneInfo Berlin = AgencyTimeZone.Resolve("Europe/Berlin");

    [Fact]
    public void Unknown_or_empty_ids_fall_back_to_turkiye()
    {
        Assert.Equal(TimeSpan.FromHours(3), AgencyTimeZone.Resolve(null).GetUtcOffset(DateTimeOffset.UtcNow));
        Assert.Equal(TimeSpan.FromHours(3), AgencyTimeZone.Resolve("Mars/Olympus").GetUtcOffset(DateTimeOffset.UtcNow));
        Assert.Equal(TimeSpan.FromHours(3), AgencyTimeZone.Resolve("  ").GetUtcOffset(DateTimeOffset.UtcNow));
        Assert.Equal(TimeSpan.Zero, AgencyTimeZone.Resolve("UTC").GetUtcOffset(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Every_offered_zone_exists_on_this_server()
    {
        foreach (var option in SettingsCatalog.TimeZones)
        {
            Assert.True(TimeZoneInfo.TryFindSystemTimeZoneById(option.Value, out _), option.Value);
        }
    }

    [Fact]
    public void The_local_date_depends_on_the_zone()
    {
        var instant = new DateTimeOffset(2026, 11, 23, 22, 30, 0, TimeSpan.Zero); // 25:30 in Istanbul = 01:30 next day

        Assert.Equal(new DateOnly(2026, 11, 24), AgencyTimeZone.Today(instant, Istanbul));
        Assert.Equal(new DateOnly(2026, 11, 23), AgencyTimeZone.Today(instant, NewYork)); // 17:30 (winter, UTC-5)
        Assert.Equal("24.11.2026 01:30", AgencyTimeZone.Format(instant, Istanbul));
    }

    [Fact]
    public void Local_times_become_the_right_utc_instants_with_and_without_daylight_saving()
    {
        var nine = new TimeOnly(9, 0);

        Assert.Equal(new DateTimeOffset(2026, 11, 23, 6, 0, 0, TimeSpan.Zero), AgencyTimeZone.LocalToUtc(new DateOnly(2026, 11, 23), nine, Istanbul));
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 14, 0, 0, TimeSpan.Zero), AgencyTimeZone.LocalToUtc(new DateOnly(2026, 1, 15), nine, NewYork)); // EST
        Assert.Equal(new DateTimeOffset(2026, 7, 15, 13, 0, 0, TimeSpan.Zero), AgencyTimeZone.LocalToUtc(new DateOnly(2026, 7, 15), nine, NewYork)); // EDT
    }

    [Fact]
    public void A_time_inside_the_spring_gap_moves_forward_and_an_autumn_overlap_takes_the_first_occurrence()
    {
        // Berlin 2026-03-29: 02:00 → 03:00 (02:30 does not exist). 2026-10-25: 03:00 → 02:00 (02:30 happens twice).
        var gap = AgencyTimeZone.LocalToUtc(new DateOnly(2026, 3, 29), new TimeOnly(2, 30), Berlin);
        var overlap = AgencyTimeZone.LocalToUtc(new DateOnly(2026, 10, 25), new TimeOnly(2, 30), Berlin);

        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), gap); // 03:00 CEST
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), overlap); // 02:30 CEST (first), not 01:30 UTC
    }

    [Fact]
    public void Schedules_run_at_the_local_clock_time_across_the_daylight_saving_change()
    {
        var daily = new ScheduleDefinition(ScheduleFrequency.Daily, 9, 0, null, null);
        var beforeChange = new DateTimeOffset(2026, 3, 6, 20, 0, 0, TimeSpan.Zero); // New York is still on EST
        var afterChange = new DateTimeOffset(2026, 3, 8, 20, 0, 0, TimeSpan.Zero); // clocks went forward on 8 March

        Assert.Equal(new DateTimeOffset(2026, 3, 7, 14, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(daily, beforeChange, NewYork)); // 09:00 EST
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 13, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(daily, afterChange, NewYork)); // 09:00 EDT
        Assert.Equal(new DateTimeOffset(2026, 3, 7, 6, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(daily, beforeChange, Istanbul));
    }

    [Fact]
    public void Weekly_and_monthly_schedules_use_the_local_calendar()
    {
        var mondayLate = new DateTimeOffset(2026, 11, 22, 23, 30, 0, TimeSpan.Zero); // Sunday 23:30 UTC = Monday 02:30 in Istanbul
        var weekly = new ScheduleDefinition(ScheduleFrequency.Weekly, 9, 0, DayOfWeek.Monday, null);

        Assert.Equal(new DateTimeOffset(2026, 11, 23, 6, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(weekly, mondayLate, Istanbul)); // same Monday 09:00
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 14, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(weekly, mondayLate, NewYork)); // still Sunday there: Monday 09:00 EST
    }

    [Theory]
    [InlineData("2026-11-23T05:30:00Z", "Europe/Istanbul", true)] // Monday 08:30
    [InlineData("2026-11-23T05:30:00Z", "Europe/Berlin", false)] // Monday 06:30: too early
    [InlineData("2026-11-23T07:30:00Z", "Europe/Berlin", true)] // Monday 08:30
    [InlineData("2026-11-23T14:00:00Z", "America/New_York", true)] // Monday 09:00 EST
    [InlineData("2026-11-23T05:30:00Z", "America/New_York", false)] // Monday 00:30
    public void The_weekly_report_is_due_on_monday_morning_in_the_agencys_zone(string now, string zone, bool due)
    {
        Assert.Equal(due, AgencyHub.Modules.Insights.Application.WeeklyReportScheduler.IsDue(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture), null, AgencyTimeZone.Resolve(zone)));
    }

    [Fact]
    public void Effective_settings_expose_the_zone_and_its_id()
    {
        var set = new EffectiveSettings(new Dictionary<string, string> { [SettingKeys.TimeZone] = "America/New_York" });

        Assert.Equal(("America/New_York", true), (set.TimeZoneId, set.TimeZone.Id.Contains("Eastern", StringComparison.Ordinal) || set.TimeZone.Id == "America/New_York"));
        Assert.Equal("Europe/Istanbul", EffectiveSettings.Empty.TimeZoneId);
    }
}
