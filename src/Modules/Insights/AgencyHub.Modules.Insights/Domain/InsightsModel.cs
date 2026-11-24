using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Insights.Domain;

/// <summary>Per-agency report and AI settings. AI is opt-in: findings leave the platform only after consent.</summary>
internal sealed class InsightSettings : Entity, ITenantOwned, IAuditableEntity
{
    public Guid AgencyId { get; private set; }

    public bool WeeklyReportEnabled { get; private set; }

    /// <summary>Consent to send analysis data (site names, URLs, findings – no personal data) to the AI provider.</summary>
    public bool AiEnabled { get; private set; }

    public DateTimeOffset? AiEnabledAtUtc { get; private set; }

    public Guid? AiEnabledBy { get; private set; }

    public DateTimeOffset? LastReportSentAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(bool weeklyReport, bool aiEnabled, Guid? actor, DateTimeOffset now)
    {
        WeeklyReportEnabled = weeklyReport;
        if (aiEnabled && !AiEnabled)
        {
            AiEnabledAtUtc = now;
            AiEnabledBy = actor;
        }

        AiEnabled = aiEnabled;
    }

    public void ReportSent(DateTimeOffset now) => LastReportSentAtUtc = now;
}

internal enum AdvisorSource
{
    /// <summary>Deterministic prioritisation (no AI configured or not consented).</summary>
    Rules = 1,
    Ai = 2,
}

/// <summary>One advisor result, kept for history and comparison with earlier analyses.</summary>
internal sealed class AdvisorRun : Entity, ITenantOwned
{
    public const int SummaryMaxLength = 4000;

    private AdvisorRun()
    {
    }

    public AdvisorRun(AdvisorSource source, string? model, string summary, string itemsJson, long inputTokens, long outputTokens, string? note, Guid? requestedBy, DateTimeOffset now)
    {
        Source = source;
        Model = model;
        Summary = summary.Length <= SummaryMaxLength ? summary : summary[..SummaryMaxLength];
        ItemsJson = itemsJson;
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        Note = note is null ? null : note.Length <= 500 ? note : note[..500];
        RequestedBy = requestedBy;
        CreatedAtUtc = now;
    }

    public Guid AgencyId { get; private set; }

    public AdvisorSource Source { get; private set; }

    public string? Model { get; private set; }

    public string Summary { get; private set; } = string.Empty;

    public string ItemsJson { get; private set; } = "[]";

    public long InputTokens { get; private set; }

    public long OutputTokens { get; private set; }

    /// <summary>Why the rule-based mode was used, or an AI error that caused the fallback.</summary>
    public string? Note { get; private set; }

    public Guid? RequestedBy { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }
}
