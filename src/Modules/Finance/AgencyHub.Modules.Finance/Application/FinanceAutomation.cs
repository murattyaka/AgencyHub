using System.Globalization;
using System.Net;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Crm.Contracts;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.Modules.Sales.Contracts;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Finance.Application;

internal sealed record AutomationResult(
    int DraftsCreated,
    int InvoicesIssued,
    int SubscriptionErrors,
    int RemindersSent,
    int ReminderErrors,
    bool DigestSent,
    int CrmTasksCreated)
{
    public string Summary =>
        string.Create(CultureInfo.InvariantCulture,
            $"subscriptions: {DraftsCreated} drafts, {InvoicesIssued} issued, {SubscriptionErrors} errors; reminders: {RemindersSent} sent, {ReminderErrors} failed; digest: {(DigestSent ? "sent" : "no")}; CRM tasks: {CrmTasksCreated}");
}

/// <summary>
/// The daily finance automation of one agency (tenant scope set by the caller). Every step is idempotent, so a second
/// run on the same day does not bill, remind or open tasks twice: subscription periods are unique per invoice, reminders
/// are unique per invoice and stage, CRM tasks per source key. Only the team digest relies on running once a day.
/// </summary>
internal sealed partial class FinanceAutomation
{
    private const int MaxPeriodsPerRun = 12;
    internal const int OverdueEventWindowDays = 7;
    private const int DefaultOverdueTaskDays = 7;
    private const int DefaultQuoteWarningDays = 3;
    private const int DefaultRenewalWarningDays = 30;

    // Parametric (ADR-048): loaded from the agency's settings at the start of each run.
    private int _overdueTaskDays = DefaultOverdueTaskDays;
    private int _quoteWarningDays = DefaultQuoteWarningDays;
    private int _renewalWarningDays = DefaultRenewalWarningDays;
    private int _overdueEventWindowDays = OverdueEventWindowDays;
    private TimeZoneInfo _zone = AgencyTimeZone.Resolve(null);

    private readonly FinanceModuleDbContext _db;
    private readonly SubscriptionBilling _billing;
    private readonly ICrmFollowUpWriter _crm;
    private readonly IQuoteDirectory _quotes;
    private readonly IAgencyMemberDirectory _members;
    private readonly IAgencyNameProvider _agencyName;
    private readonly IEmailSender _email;
    private readonly IEnumerable<ISettingsReader> _settings;
    private readonly IEnumerable<IAutomationEventPublisher> _automation;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FinanceAutomation> _logger;

    public FinanceAutomation(
        FinanceModuleDbContext db,
        SubscriptionBilling billing,
        ICrmFollowUpWriter crm,
        IQuoteDirectory quotes,
        IAgencyMemberDirectory members,
        IAgencyNameProvider agencyName,
        IEmailSender email,
        IEnumerable<ISettingsReader> settings,
        IEnumerable<IAutomationEventPublisher> automation,
        TimeProvider timeProvider,
        ILogger<FinanceAutomation> logger)
    {
        _automation = automation;
        _db = db;
        _billing = billing;
        _crm = crm;
        _quotes = quotes;
        _members = members;
        _agencyName = agencyName;
        _email = email;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Business dates follow the agency's time zone (default Türkiye), loaded at the start of each run.</summary>
    public DateOnly Today => AgencyTimeZone.Today(_timeProvider.GetUtcNow(), _zone);

    /// <summary>Due time for automation tasks: 10:00 Turkey time on <paramref name="day"/>.</summary>
    private DateTimeOffset TaskDue(DateOnly day) => AgencyTimeZone.LocalToUtc(day, new TimeOnly(10, 0), _zone);

    private async Task LoadParametersAsync(CancellationToken ct)
    {
        if (_settings.FirstOrDefault() is not { } reader)
        {
            return;
        }

        var s = await reader.GetAsync(ct);
        _overdueTaskDays = s.GetInt(SettingKeys.FinanceOverdueTaskDays, DefaultOverdueTaskDays);
        _quoteWarningDays = s.GetInt(SettingKeys.FinanceQuoteWarningDays, DefaultQuoteWarningDays);
        _renewalWarningDays = s.GetInt(SettingKeys.FinanceRenewalWarningDays, DefaultRenewalWarningDays);
        _overdueEventWindowDays = s.GetInt(SettingKeys.FinanceOverdueEventWindowDays, OverdueEventWindowDays);
        _zone = s.TimeZone;
    }

    public async Task<AutomationResult> RunAsync(CancellationToken ct)
    {
        await LoadParametersAsync(ct);
        var today = Today;
        var settings = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(ct);
        var (drafts, issued, subscriptionErrors) = await BillSubscriptionsAsync(today, ct);
        var tasks = await CreateCrmTasksAsync(today, ct);
        await PublishOverdueEventsAsync(today, ct);
        var (sent, failed) = settings?.ClientRemindersEnabled == true ? await SendRemindersAsync(today, settings.InvoiceNotes, ct) : (0, 0);
        var digest = settings?.TeamDigestEnabled != false && await SendDigestAsync(today, ct);

        var result = new AutomationResult(drafts, issued, subscriptionErrors, sent, failed, digest, tasks);
        var state = await _db.AutomationStates.SingleOrDefaultAsync(ct);
        if (state is null)
        {
            state = new AutomationState();
            _db.AutomationStates.Add(state);
        }

        state.Ran(today, _timeProvider.GetUtcNow(), result.Summary);
        await _db.SaveChangesAsync(ct);
        return result;
    }

    // ---- Subscriptions -----------------------------------------------------------------------------

    private async Task<(int Drafts, int Issued, int Errors)> BillSubscriptionsAsync(DateOnly today, CancellationToken ct)
    {
        int drafts = 0, issued = 0, errors = 0;
        var due = await _db.Subscriptions.AsNoTracking()
            .Where(s => s.Status == SubscriptionStatus.Active && s.NextInvoiceDate != null && s.NextInvoiceDate <= today)
            .Select(s => s.Id).ToListAsync(ct);
        foreach (var id in due)
        {
            // Catch up missed periods (e.g. the Worker was down), at most a year per run.
            for (var i = 0; i < MaxPeriodsPerRun; i++)
            {
                var result = await _billing.InvoiceNextPeriodAsync(id, today, ct);
                if (result.Outcome == SubscriptionRunOutcome.DraftCreated)
                {
                    drafts++;
                }
                else if (result.Outcome == SubscriptionRunOutcome.Issued)
                {
                    issued++;
                }
                else
                {
                    errors += result.Outcome == SubscriptionRunOutcome.Failed ? 1 : 0;
                    break;
                }
            }
        }

        return (drafts, issued, errors);
    }

    // ---- Akış Stüdyosu ------------------------------------------------------------------------------

    /// <summary>
    /// Sales invoices that went overdue within the last days of the agency setting (default <see cref="OverdueEventWindowDays"/>) are reported once as
    /// "invoice.overdue" (the event key has no date). The window keeps the first run after an upgrade or an outage
    /// from flooding workflows with old debts.
    /// </summary>
    private async Task PublishOverdueEventsAsync(DateOnly today, CancellationToken ct)
    {
        if (!_automation.Any())
        {
            return;
        }

        var from = today.AddDays(-_overdueEventWindowDays);
        var overdue = await _db.Invoices.AsNoTracking()
            .Where(i => i.Kind == InvoiceKind.Sales && i.Status == InvoiceStatus.Issued && i.DueDate < today && i.DueDate >= from
                && i.GrandTotal - i.PaidAmount - i.ReturnedAmount > 0)
            .OrderBy(i => i.DueDate).Take(200)
            .ToListAsync(ct);
        foreach (var invoice in overdue)
        {
            foreach (var publisher in _automation)
            {
                await publisher.PublishAsync(InvoiceAutomationData.OverdueEvent(invoice, today), ct);
            }
        }
    }

    // ---- CRM follow-ups ----------------------------------------------------------------------------

    private async Task<int> CreateCrmTasksAsync(DateOnly today, CancellationToken ct)
    {
        var created = 0;
        var due = TaskDue(today);

        var overdueLimit = today.AddDays(-_overdueTaskDays);
        var overdue = await _db.Invoices.AsNoTracking()
            .Where(i => i.Kind == InvoiceKind.Sales && i.Status == InvoiceStatus.Issued && i.DueDate <= overdueLimit && i.GrandTotal - i.PaidAmount - i.ReturnedAmount > 0)
            .OrderBy(i => i.DueDate).Take(200)
            .Select(i => new { i.Id, i.ClientId, i.Number, i.Currency, Open = i.GrandTotal - i.PaidAmount - i.ReturnedAmount, i.DueDate, i.CreatedBy })
            .ToListAsync(ct);
        foreach (var i in overdue)
        {
            var days = today.DayNumber - i.DueDate.DayNumber;
            created += await _crm.CreateFollowUpAsync(new CrmFollowUp(i.ClientId, null,
                $"Tahsilat araması: {i.Number} ({ReminderEmail.Amount(i.Open, i.Currency)} açık)",
                $"{i.Number} faturasının vadesi {days} gün önce geçti ({i.DueDate:dd.MM.yyyy}).",
                due, i.CreatedBy, $"invoice-overdue:{i.Id}"), ct) ? 1 : 0;
        }

        foreach (var q in await _quotes.ListExpiringAsync(today, today.AddDays(_quoteWarningDays), ct))
        {
            created += await _crm.CreateFollowUpAsync(new CrmFollowUp(q.ClientId, q.OpportunityId,
                $"Teklif süresi doluyor: {q.DisplayNumber}",
                $"\"{q.Title}\" teklifinin geçerliliği {q.ValidUntil:dd.MM.yyyy} tarihinde bitiyor. Müşteriyle görüşüp karar alın veya revize edin.",
                due, q.CreatedBy, $"quote-expiring:{q.Id}"), ct) ? 1 : 0;
        }

        var renewalLimit = today.AddDays(_renewalWarningDays);
        var renewals = await _db.Subscriptions
            // Any status: the last period is usually billed (→ Ended) before the service actually stops.
            .Where(s => s.EndDate != null && s.EndDate >= today && s.EndDate <= renewalLimit && s.RenewalTaskCreatedAtUtc == null)
            .ToListAsync(ct);
        foreach (var s in renewals)
        {
            created += await _crm.CreateFollowUpAsync(new CrmFollowUp(s.ClientId, null,
                $"Abonelik yenileme: {s.Title}",
                $"Abonelik {s.EndDate:dd.MM.yyyy} tarihinde bitiyor. Yenileme teklifi hazırlayın veya bitiş tarihini uzatın.",
                due, s.CreatedBy, $"subscription-renewal:{s.Id}:{s.EndDate:yyyyMMdd}"), ct) ? 1 : 0;
            s.MarkRenewalTask(_timeProvider.GetUtcNow());
        }

        await _db.SaveChangesAsync(ct);
        return created;
    }

    // ---- Client reminders --------------------------------------------------------------------------

    private async Task<(int Sent, int Failed)> SendRemindersAsync(DateOnly today, string? footer, CancellationToken ct)
    {
        int sent = 0, failed = 0;
        var horizon = today.AddDays(3);
        var invoices = await _db.Invoices.AsNoTracking()
            .Where(i => i.Kind == InvoiceKind.Sales && i.Status == InvoiceStatus.Issued && i.DueDate <= horizon && i.BillingEmail != null
                && i.GrandTotal - i.PaidAmount - i.ReturnedAmount > 0)
            .OrderBy(i => i.DueDate).Take(500).ToListAsync(ct);
        if (invoices.Count == 0)
        {
            return (0, 0);
        }

        var ids = invoices.Select(i => i.Id).ToList();
        var clientIds = invoices.Select(i => i.ClientId).Distinct().ToList();
        var optedOut = (await _db.ClientBillings.AsNoTracking().Where(b => clientIds.Contains(b.ClientId) && b.RemindersDisabled).Select(b => b.ClientId).ToListAsync(ct)).ToHashSet();
        var previous = (await _db.InvoiceReminders.AsNoTracking().Where(r => ids.Contains(r.InvoiceId)).Select(r => new { r.InvoiceId, r.Stage }).ToListAsync(ct))
            .GroupBy(r => r.InvoiceId).ToDictionary(g => g.Key, g => g.Max(r => r.Stage));
        var agency = await _agencyName.GetCurrentAgencyNameAsync(ct) ?? ProductInfo.Name;

        foreach (var invoice in invoices.Where(i => !optedOut.Contains(i.ClientId)))
        {
            // Only the stage of today, and never an earlier stage after a later one (no reminder storm after an outage).
            if (InvoiceReminder.StageFor(invoice.DueDate, today) is not { } stage || (previous.TryGetValue(invoice.Id, out var last) && last >= stage))
            {
                continue;
            }

            var (subject, html, text) = ReminderEmail.Render(agency, invoice, stage, today, footer);
            try
            {
                await _email.SendAsync(new EmailMessage([invoice.BillingEmail!], subject, html, text), ct);
                _db.InvoiceReminders.Add(new InvoiceReminder(invoice.Id, stage, invoice.BillingEmail!, _timeProvider.GetUtcNow()));
                await _db.SaveChangesAsync(ct);
                sent++;
            }
            catch (Exception ex) when (EmailFailure.IsDeliveryFailure(ex))
            {
                failed++;
                LogReminderFailed(_logger, invoice.Id, ex);
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear(); // recorded concurrently
            }
        }

        return (sent, failed);
    }

    // ---- Team digest -------------------------------------------------------------------------------

    private async Task<bool> SendDigestAsync(DateOnly today, CancellationToken ct)
    {
        var overdue = await _db.Invoices.AsNoTracking()
            .Where(i => i.Kind == InvoiceKind.Sales && i.Status == InvoiceStatus.Issued && i.DueDate < today && i.GrandTotal - i.PaidAmount - i.ReturnedAmount > 0)
            .OrderBy(i => i.DueDate).Take(200)
            .Select(i => new { i.Number, i.BillingName, i.DueDate, i.Currency, Open = i.GrandTotal - i.PaidAmount - i.ReturnedAmount })
            .ToListAsync(ct);
        var drafts = await _db.Invoices.CountAsync(i => i.Status == InvoiceStatus.Draft && i.SubscriptionId != null, ct);
        if (overdue.Count == 0 && drafts == 0)
        {
            return false;
        }

        var admins = await _members.GetAdministratorsAsync(ct);
        if (admins.Count == 0)
        {
            return false;
        }

        var agency = await _agencyName.GetCurrentAgencyNameAsync(ct) ?? ProductInfo.Name;
        var rows = string.Concat(overdue.Select(i =>
            $"<tr><td>{E(i.Number)}</td><td>{E(i.BillingName)}</td><td>{i.DueDate:dd.MM.yyyy}</td><td style=\"text-align:right\">{E(ReminderEmail.Amount(i.Open, i.Currency))}</td></tr>"));
        var totals = string.Join(" + ", overdue.GroupBy(i => i.Currency).Select(g => ReminderEmail.Amount(g.Sum(i => i.Open), g.Key)));
        var html = $"""
            <p>{E(agency)} – {today:dd.MM.yyyy} finans özeti</p>
            <p><strong>Vadesi geçmiş {overdue.Count} fatura</strong>{(overdue.Count > 0 ? $" · toplam {E(totals)}" : string.Empty)}</p>
            {(overdue.Count > 0 ? $"<table cellpadding=\"4\"><tr><th>No</th><th>Müşteri</th><th>Vade</th><th>Açık</th></tr>{rows}</table>" : string.Empty)}
            {(drafts > 0 ? $"<p>Aboneliklerden oluşan, kesilmeyi bekleyen <strong>{drafts}</strong> taslak fatura var.</p>" : string.Empty)}
            """;
        var text = $"{agency} – {today:dd.MM.yyyy} finans özeti{Environment.NewLine}Vadesi geçmiş {overdue.Count} fatura {totals}{Environment.NewLine}Bekleyen abonelik taslağı: {drafts}";
        var subject = overdue.Count > 0
            ? $"{agency}: {overdue.Count} vadesi geçmiş fatura"
            : $"{agency}: {drafts} abonelik faturası kesilmeyi bekliyor";
        try
        {
            await _email.SendAsync(new EmailMessage(admins.Select(a => a.Email).ToList(), subject, html, text), ct);
            return true;
        }
        catch (Exception ex) when (EmailFailure.IsDeliveryFailure(ex))
        {
            LogDigestFailed(_logger, ex);
            return false;
        }
    }

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payment reminder for invoice {InvoiceId} failed")]
    private static partial void LogReminderFailed(ILogger logger, Guid invoiceId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Finance digest e-mail failed")]
    private static partial void LogDigestFailed(ILogger logger, Exception exception);
}

/// <summary>Payment reminder e-mail. Every value is HTML-encoded; no links, images or tracking.</summary>
internal static class ReminderEmail
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public static string Amount(decimal amount, string currency) => amount.ToString("N2", Turkish) + " " + currency;

    public static (string Subject, string Html, string Text) Render(string agency, Invoice invoice, ReminderStage stage, DateOnly today, string? footer)
    {
        var open = Amount(invoice.OpenAmount, invoice.Currency);
        var due = invoice.DueDate.ToString("dd.MM.yyyy", Turkish);
        var days = today.DayNumber - invoice.DueDate.DayNumber;
        var (subject, sentence) = stage switch
        {
            ReminderStage.Upcoming => ($"{invoice.Number} numaralı faturanızın vadesi yaklaşıyor", $"{invoice.Number} numaralı faturanızın vadesi {due}. Açık tutar: {open}."),
            ReminderStage.Due => ($"{invoice.Number} numaralı faturanızın vadesi geldi", $"{invoice.Number} numaralı faturanızın vadesi {due} tarihinde doldu. Açık tutar: {open}."),
            _ => ($"Hatırlatma: {invoice.Number} numaralı faturanın ödemesi gecikti", $"{invoice.Number} numaralı faturanızın vadesi {days} gün önce ({due}) doldu. Açık tutar: {open}."),
        };
        subject = $"{agency}: {subject}";
        var html = $"""
            <p>Sayın {E(invoice.BillingName)},</p>
            <p>{E(sentence)}</p>
            <p>Ödemeyi yaptıysanız bu mesajı dikkate almayınız.</p>
            {(footer is null ? string.Empty : $"<p style=\"white-space:pre-line\">{E(footer)}</p>")}
            <p>Saygılarımızla,<br>{E(agency)}</p>
            """;
        var text = $"Sayın {invoice.BillingName},\n\n{sentence}\nÖdemeyi yaptıysanız bu mesajı dikkate almayınız.\n{(footer is null ? string.Empty : "\n" + footer + "\n")}\nSaygılarımızla,\n{agency}";
        return (subject, html, text);
    }

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
}

internal sealed class FinanceAutomationOptions
{
    public const string SectionName = "Finance:Automation";

    public bool Enabled { get; set; } = true;

    /// <summary>Earliest hour (Turkey time) of the daily run, so reminders arrive in the morning.</summary>
    public int RunHour { get; set; } = 8;

    public int TickMinutes { get; set; } = 5;
}

/// <summary>Worker-only: runs <see cref="FinanceAutomation"/> once a day per active agency (ids from the Agency module).</summary>
internal sealed partial class FinanceAutomationScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<FinanceAutomationOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FinanceAutomationScheduler> _logger;

    public FinanceAutomationScheduler(IServiceScopeFactory scopes, IOptions<FinanceAutomationOptions> options, TimeProvider timeProvider, ILogger<FinanceAutomationScheduler> logger)
    {
        _scopes = scopes;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, _options.Value.TickMinutes)), _timeProvider);
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(_logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task TickAsync(CancellationToken ct)
    {
        var nowUtc = _timeProvider.GetUtcNow();
        IReadOnlyList<Guid> agencies;
        using (var scope = _scopes.CreateScope())
        {
            agencies = await scope.ServiceProvider.GetRequiredService<IActiveAgencyDirectory>().ListActiveAgencyIdsAsync(ct);
        }

        foreach (var agencyId in agencies)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
                var db = scope.ServiceProvider.GetRequiredService<FinanceModuleDbContext>();

                // The daily run hour is an agency parameter (ADR-048); appsettings stays the fallback.
                var runHour = _options.Value.RunHour;
                var zone = AgencyTimeZone.Resolve(null);
                if (scope.ServiceProvider.GetServices<ISettingsReader>().FirstOrDefault() is { } reader)
                {
                    var settings = await reader.GetAsync(ct);
                    runHour = settings.GetInt(SettingKeys.FinanceRunHour, runHour);
                    zone = settings.TimeZone; // each agency's own morning, in its own zone
                }

                var local = AgencyTimeZone.ToLocal(nowUtc, zone);
                if (local.Hour < runHour)
                {
                    continue;
                }

                var today = DateOnly.FromDateTime(local.DateTime);
                if (await db.AutomationStates.AsNoTracking().AnyAsync(s => s.LastRunDate == today, ct))
                {
                    continue;
                }

                var result = await scope.ServiceProvider.GetRequiredService<FinanceAutomation>().RunAsync(ct);
                LogRan(_logger, agencyId, result.Summary);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogAgencyFailed(_logger, ex, agencyId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Finance automation tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Finance automation for agency {AgencyId}: {Summary}")]
    private static partial void LogRan(ILogger logger, Guid agencyId, string summary);

    [LoggerMessage(Level = LogLevel.Error, Message = "Finance automation failed for agency {AgencyId}")]
    private static partial void LogAgencyFailed(ILogger logger, Exception exception, Guid agencyId);
}
