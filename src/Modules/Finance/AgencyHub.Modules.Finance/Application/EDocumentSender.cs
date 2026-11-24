using System.Security.Cryptography;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Finance.Application;

internal static class EInvoiceSecrets
{
    public const string Purpose = "AgencyHub.Finance.EInvoiceCredentials.v1";
}

/// <summary>
/// Worker-side processing of one e-document (tenant scope set by the caller): prepare (recipient lookup, type,
/// GİB number, UBL) → send → poll status → optional e-Arşiv cancellation. Each step is saved before the next network
/// call, so a crash never sends a document twice with different numbers (providers are idempotent on the ETTN).
/// </summary>
internal sealed partial class EDocumentSender
{
    private readonly FinanceModuleDbContext _db;
    private readonly IEnumerable<IEInvoiceProvider> _providers;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EDocumentSender> _logger;

    public EDocumentSender(FinanceModuleDbContext db, IEnumerable<IEInvoiceProvider> providers, IDataProtectionProvider dataProtection, TimeProvider timeProvider, ILogger<EDocumentSender> logger)
    {
        _db = db;
        _providers = providers;
        _protector = dataProtection.CreateProtector(EInvoiceSecrets.Purpose);
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    public async Task ProcessAsync(Guid documentId, CancellationToken ct)
    {
        var doc = await _db.EDocuments.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is null || doc.NextAttemptAtUtc is null || doc.NextAttemptAtUtc > Now)
        {
            return;
        }

        var settings = await _db.EInvoiceSetup.SingleOrDefaultAsync(ct);
        var provider = settings is null ? null : _providers.FirstOrDefault(p => p.Kind == settings.Provider);
        if (settings is null || provider is null || settings.MissingForSending() is { Count: > 0 })
        {
            await FailAsync(doc, "e-document settings are incomplete: " + string.Join(", ", settings?.MissingForSending() ?? ["no settings"]), ct);
            return;
        }

        ProviderCredentials credentials;
        try
        {
            credentials = new ProviderCredentials(settings.Username!, _protector.Unprotect(settings.ProtectedSecret!), settings.SenderAlias, settings.Seller!.TaxNumber);
        }
        catch (CryptographicException)
        {
            await FailAsync(doc, "The stored integrator secret cannot be decrypted (key ring changed). Enter it again.", ct);
            return;
        }

        try
        {
            if (doc.CancelRequestedAtUtc is not null && doc.Status != EDocumentStatus.Cancelled)
            {
                await CancelAsync(doc, provider, credentials, ct);
            }
            else if (doc.Status == EDocumentStatus.Queued)
            {
                await SendAsync(doc, settings, provider, credentials, ct);
            }
            else if (doc.Status == EDocumentStatus.Submitted)
            {
                await PollAsync(doc, provider, credentials, ct);
            }
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear(); // a concurrent change (row version); the next tick works on fresh data
        }
    }

    private async Task SendAsync(EDocument doc, EInvoiceSettings settings, IEInvoiceProvider provider, ProviderCredentials credentials, CancellationToken ct)
    {
        if (!doc.IsPrepared)
        {
            var invoice = await _db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == doc.InvoiceId, ct);
            RecipientInfo? recipient = null;
            if (invoice.TaxNumber is { Length: 10 or 11 } taxNumber)
            {
                var (outcome, found, error) = await provider.LookupRecipientAsync(credentials, taxNumber, ct);
                if (outcome != ProviderOutcome.Ok)
                {
                    await RecordErrorAsync(doc, outcome, "Recipient lookup: " + error, ct);
                    return;
                }

                recipient = found;
            }

            var type = recipient is null ? EDocumentType.EArchive : EDocumentType.EInvoice;
            var profile = UblTrWriter.ProfileFor(type, settings.DefaultProfile);
            var series = type == EDocumentType.EInvoice ? DocumentSeries.EInvoice : DocumentSeries.EArchive;
            var counter = await _db.Counters.SingleOrDefaultAsync(c => c.Series == series && c.Year == invoice.IssueDate.Year, ct);
            if (counter is null)
            {
                counter = new DocumentCounter(series, invoice.IssueDate.Year);
                _db.Counters.Add(counter);
            }

            var number = EInvoiceSettings.FormatOfficialNumber(type == EDocumentType.EInvoice ? settings.EInvoicePrefix : settings.EArchivePrefix, invoice.IssueDate.Year, counter.Next());
            var original = invoice.OriginalInvoiceId is { } originalId
                ? await _db.Invoices.AsNoTracking().Where(i => i.Id == originalId).Select(i => new { i.Id, i.IssueDate }).SingleOrDefaultAsync(ct)
                : null;
            var originalOfficial = original is null
                ? null
                : await _db.EDocuments.AsNoTracking().Where(d => d.InvoiceId == original.Id).Select(d => d.OfficialNumber).SingleOrDefaultAsync(ct);
            var originalInternal = original is null ? null : await _db.Invoices.AsNoTracking().Where(i => i.Id == original.Id).Select(i => i.Number).SingleAsync(ct);

            var xml = UblTrWriter.Write(new UblDocument(type, profile, number, doc.Ettn, invoice.IssuedAtUtc ?? Now, invoice.Kind == InvoiceKind.Return,
                originalOfficial ?? originalInternal, original?.IssueDate, settings.Seller!, invoice));
            doc.Prepare(type, profile, recipient?.Alias, number, xml);
            await _db.SaveChangesAsync(ct); // number + document together: the number is never lost by a crash after this point
        }

        var result = await provider.SendAsync(credentials, new OutgoingDocument(doc.Type!.Value, doc.ProfileId!, doc.OfficialNumber!, doc.Ettn, doc.ReceiverAlias, doc.Xml!), ct);
        if (result.Outcome == ProviderOutcome.Ok)
        {
            doc.MarkSubmitted(result.ProviderReference, result.OfficialNumber, Now);
            await _db.SaveChangesAsync(ct);
            LogSubmitted(_logger, doc.Id, doc.OfficialNumber!);
            return;
        }

        await RecordErrorAsync(doc, result.Outcome, result.Error, ct);
    }

    private async Task PollAsync(EDocument doc, IEInvoiceProvider provider, ProviderCredentials credentials, CancellationToken ct)
    {
        var result = await provider.GetStatusAsync(credentials, doc.Type!.Value, doc.Ettn, doc.ProviderReference, ct);
        doc.ApplyStatus(result.Outcome == ProviderOutcome.Ok ? result.Status : EDocumentStatus.Submitted, result.Message, Now);
        await _db.SaveChangesAsync(ct);
    }

    private async Task CancelAsync(EDocument doc, IEInvoiceProvider provider, ProviderCredentials credentials, CancellationToken ct)
    {
        var (outcome, error) = await provider.CancelArchiveAsync(credentials, doc.Ettn, ct);
        if (outcome == ProviderOutcome.Ok)
        {
            doc.MarkCancelled(Now);
        }
        else
        {
            doc.CancelFailed(error ?? "unknown error", Now);
        }

        await _db.SaveChangesAsync(ct);
    }

    private async Task RecordErrorAsync(EDocument doc, ProviderOutcome outcome, string? error, CancellationToken ct)
    {
        if (outcome == ProviderOutcome.Temporary)
        {
            doc.MarkTemporaryError(error ?? "Temporary error", Now);
        }
        else
        {
            doc.MarkFailed(error ?? "Rejected by the integrator");
        }

        await _db.SaveChangesAsync(ct);
        LogFailed(_logger, doc.Id, outcome, error);
    }

    private async Task FailAsync(EDocument doc, string error, CancellationToken ct)
    {
        doc.MarkFailed(error);
        await _db.SaveChangesAsync(ct);
        LogFailed(_logger, doc.Id, ProviderOutcome.Permanent, error);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "e-document {DocumentId} submitted as {OfficialNumber}")]
    private static partial void LogSubmitted(ILogger logger, Guid documentId, string officialNumber);

    [LoggerMessage(Level = LogLevel.Warning, Message = "e-document {DocumentId} not sent ({Outcome}): {Error}")]
    private static partial void LogFailed(ILogger logger, Guid documentId, ProviderOutcome outcome, string? error);
}

internal sealed class EDocumentOptions
{
    public const string SectionName = "Finance:EDocuments";

    public bool Enabled { get; set; } = true;

    public int TickSeconds { get; set; } = 15;

    public int BatchSize { get; set; } = 20;
}

/// <summary>Worker-only: finds due e-documents across agencies (ids and timing only) and processes each in its tenant scope.</summary>
internal sealed partial class EDocumentScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<EDocumentOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EDocumentScheduler> _logger;

    public EDocumentScheduler(IServiceScopeFactory scopes, IOptions<EDocumentOptions> options, TimeProvider timeProvider, ILogger<EDocumentScheduler> logger)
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

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, _options.Value.TickSeconds)), _timeProvider);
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
        var now = _timeProvider.GetUtcNow();
        List<(Guid Id, Guid AgencyId)> due;
        using (var scope = _scopes.CreateScope())
        {
            // SECURITY REVIEWED: platform scheduler reads only ids and timing across tenants; work runs per tenant.
            due = await scope.ServiceProvider.GetRequiredService<FinanceModuleDbContext>().EDocuments
                .IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName]).AsNoTracking()
                .Where(d => d.NextAttemptAtUtc != null && d.NextAttemptAtUtc <= now)
                .OrderBy(d => d.NextAttemptAtUtc)
                .Take(_options.Value.BatchSize)
                .Select(d => new ValueTuple<Guid, Guid>(d.Id, d.AgencyId))
                .ToListAsync(ct);
        }

        foreach (var (id, agencyId) in due)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
                await scope.ServiceProvider.GetRequiredService<EDocumentSender>().ProcessAsync(id, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogDocumentFailed(_logger, ex, id);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "e-document scheduler tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "e-document {DocumentId} processing failed")]
    private static partial void LogDocumentFailed(ILogger logger, Exception exception, Guid documentId);
}
