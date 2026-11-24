using AgencyHub.Modules.Finance.Domain;
using AgencyHub.SharedKernel.Errors;
using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Application;

// ---- Contracts -------------------------------------------------------------------------------------

/// <summary>
/// Secret is write-only: null keeps the stored one, ClearSecret removes it. Seller details are what GİB sees as the
/// issuer, so they must match the integrator account.
/// </summary>
internal sealed record EInvoiceSettingsRequest(
    EInvoiceProviderKind Provider,
    bool IsEnabled,
    string? Username,
    string? Secret,
    bool ClearSecret,
    string? SenderAlias,
    string SellerLegalName,
    string SellerTaxNumber,
    string SellerTaxOffice,
    string SellerAddress,
    string? SellerDistrict,
    string SellerCity,
    string? SellerEmail,
    string? SellerPhone,
    string EInvoicePrefix,
    string EArchivePrefix,
    EInvoiceProfile DefaultProfile,
    bool AutoSendOnIssue);

internal sealed record EInvoiceSettingsResponse(
    EInvoiceProviderKind Provider,
    bool IsEnabled,
    string? Username,
    bool HasSecret,
    string? SenderAlias,
    string? SellerLegalName,
    string? SellerTaxNumber,
    string? SellerTaxOffice,
    string? SellerAddress,
    string? SellerDistrict,
    string? SellerCity,
    string? SellerEmail,
    string? SellerPhone,
    string EInvoicePrefix,
    string EArchivePrefix,
    EInvoiceProfile DefaultProfile,
    bool AutoSendOnIssue,
    IReadOnlyList<string> Missing);

internal sealed record EDocumentResponse(
    Guid Id,
    Guid InvoiceId,
    string? InvoiceNumber,
    Guid Ettn,
    EDocumentType? Type,
    string? ProfileId,
    string? OfficialNumber,
    EDocumentStatus Status,
    string? ReceiverAlias,
    int Attempts,
    DateTimeOffset? NextAttemptAtUtc,
    string? LastError,
    DateTimeOffset? SubmittedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    DateTimeOffset? CancelRequestedAtUtc,
    DateTimeOffset CreatedAtUtc);

internal sealed class EInvoiceSettingsRequestValidator : AbstractValidator<EInvoiceSettingsRequest>
{
    public EInvoiceSettingsRequestValidator()
    {
        RuleFor(x => x.Provider).IsInEnum();
        RuleFor(x => x.DefaultProfile).IsInEnum();
        RuleFor(x => x.Username).MaximumLength(200);
        RuleFor(x => x.Secret).MaximumLength(500);
        RuleFor(x => x.SenderAlias).MaximumLength(200);
        RuleFor(x => x.SellerLegalName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.SellerTaxNumber).NotEmpty().Matches(Rules.TaxNumberPattern).WithMessage("Tax number must be 10 (VKN) or 11 (TCKN) digits.");
        RuleFor(x => x.SellerTaxOffice).NotEmpty().MaximumLength(100);
        RuleFor(x => x.SellerAddress).NotEmpty().MaximumLength(500);
        RuleFor(x => x.SellerDistrict).MaximumLength(100);
        RuleFor(x => x.SellerCity).NotEmpty().MaximumLength(100);
        RuleFor(x => x.SellerEmail).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.SellerEmail));
        RuleFor(x => x.SellerPhone).MaximumLength(30);
        RuleFor(x => x.EInvoicePrefix).NotEmpty().Matches("^[A-Za-z0-9]{3}$").WithMessage("The series must be exactly 3 letters or digits.");
        RuleFor(x => x.EArchivePrefix).NotEmpty().Matches("^[A-Za-z0-9]{3}$").WithMessage("The series must be exactly 3 letters or digits.");
        RuleFor(x => x).Must(x => !string.Equals(x.EInvoicePrefix, x.EArchivePrefix, StringComparison.OrdinalIgnoreCase))
            .WithMessage("e-Fatura and e-Arşiv series must differ.");
    }
}

// ---- Service ---------------------------------------------------------------------------------------

internal sealed partial class FinanceService
{
    public async Task<EInvoiceSettingsResponse> EInvoiceSettingsAsync(CancellationToken ct)
    {
        var s = await _db.EInvoiceSetup.AsNoTracking().SingleOrDefaultAsync(ct) ?? new EInvoiceSettings(EInvoiceProviderKind.Simulator);
        return new EInvoiceSettingsResponse(s.Provider, s.IsEnabled, s.Username, s.HasSecret, s.SenderAlias, s.SellerLegalName, s.SellerTaxNumber, s.SellerTaxOffice,
            s.SellerAddress, s.SellerDistrict, s.SellerCity, s.SellerEmail, s.SellerPhone, s.EInvoicePrefix, s.EArchivePrefix, s.DefaultProfile, s.AutoSendOnIssue,
            s.MissingForSending());
    }

    public async Task<EInvoiceSettingsResponse> UpdateEInvoiceSettingsAsync(EInvoiceSettingsRequest r, CancellationToken ct)
    {
        await ValidateAsync(r, ct);
        var s = await _db.EInvoiceSetup.SingleOrDefaultAsync(ct);
        if (s is null)
        {
            s = new EInvoiceSettings(r.Provider);
            _db.EInvoiceSetup.Add(s);
        }

        Guard(() => s.Update(r.Provider, r.IsEnabled, r.Username, r.SenderAlias,
            new SellerInfo(r.SellerLegalName, r.SellerTaxNumber, r.SellerTaxOffice, r.SellerAddress, r.SellerDistrict, r.SellerCity, r.SellerEmail, r.SellerPhone),
            r.EInvoicePrefix, r.EArchivePrefix, r.DefaultProfile, r.AutoSendOnIssue));
        if (r.ClearSecret)
        {
            s.ClearSecret();
        }
        else if (!string.IsNullOrEmpty(r.Secret))
        {
            s.SetProtectedSecret(_dataProtection.CreateProtector(EInvoiceSecrets.Purpose).Protect(r.Secret));
        }

        await _db.SaveChangesAsync(ct);
        return await EInvoiceSettingsAsync(ct);
    }

    public async Task<IReadOnlyList<EDocumentResponse>> EDocumentsAsync(EDocumentStatus? status, CancellationToken ct)
    {
        var docs = await _db.EDocuments.AsNoTracking().Where(d => status == null || d.Status == status)
            .OrderByDescending(d => d.CreatedAtUtc).Take(200).ToListAsync(ct);
        var ids = docs.Select(d => d.InvoiceId).ToList();
        var numbers = await _db.Invoices.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Number, ct);
        return docs.Select(d => ToResponse(d, numbers.GetValueOrDefault(d.InvoiceId))).ToList();
    }

    public async Task<EDocumentResponse?> EDocumentForInvoiceAsync(Guid invoiceId, CancellationToken ct)
    {
        var invoice = await _db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId, ct) ?? throw new NotFoundException("Invoice", invoiceId);
        var doc = await _db.EDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.InvoiceId == invoiceId, ct);
        return doc is null ? null : ToResponse(doc, invoice.Number);
    }

    /// <summary>Queues an issued invoice for e-Fatura/e-Arşiv; the Worker decides the type and sends it. A failed one is re-queued.</summary>
    public async Task<EDocumentResponse> QueueEDocumentAsync(Guid invoiceId, CancellationToken ct)
    {
        var invoice = await _db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId, ct) ?? throw new NotFoundException("Invoice", invoiceId);
        if (invoice.Status != InvoiceStatus.Issued)
        {
            throw new BusinessRuleException("Only issued invoices can be sent as e-documents.");
        }

        await EnsureEInvoiceReadyAsync(ct);
        var doc = await _db.EDocuments.SingleOrDefaultAsync(d => d.InvoiceId == invoiceId, ct);
        if (doc is null)
        {
            doc = new EDocument(invoiceId, Guid.NewGuid(), Now);
            _db.EDocuments.Add(doc);
        }
        else if (doc.Status == EDocumentStatus.Failed)
        {
            doc.Retry(Now);
        }
        else
        {
            throw new ConflictException("The invoice already has an e-document.");
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            throw new ConflictException("The invoice already has an e-document.");
        }

        return ToResponse(doc, invoice.Number);
    }

    /// <summary>Asks the Worker to cancel a sent e-Arşiv at the integrator (e-Fatura cancellations go through GİB).</summary>
    public async Task<EDocumentResponse> RequestEDocumentCancelAsync(Guid invoiceId, CancellationToken ct)
    {
        var doc = await _db.EDocuments.SingleOrDefaultAsync(d => d.InvoiceId == invoiceId, ct) ?? throw new NotFoundException("EDocument", invoiceId);
        Guard(() => doc.RequestCancel(Now));
        await _db.SaveChangesAsync(ct);
        return ToResponse(doc, await _db.Invoices.Where(i => i.Id == invoiceId).Select(i => i.Number).SingleOrDefaultAsync(ct));
    }

    /// <summary>The UBL exactly as sent (archive copy); null until the Worker prepared the document.</summary>
    public async Task<(string FileName, string Xml)> EDocumentXmlAsync(Guid invoiceId, CancellationToken ct)
    {
        var doc = await _db.EDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.InvoiceId == invoiceId, ct) ?? throw new NotFoundException("EDocument", invoiceId);
        return doc.Xml is null || doc.OfficialNumber is null
            ? throw new BusinessRuleException("The e-document has not been prepared yet.")
            : ($"{doc.OfficialNumber}.xml", doc.Xml);
    }

    private async Task EnsureEInvoiceReadyAsync(CancellationToken ct)
    {
        var settings = await _db.EInvoiceSetup.AsNoTracking().SingleOrDefaultAsync(ct);
        var missing = settings?.MissingForSending() ?? ["e-document settings"];
        if (missing.Count > 0)
        {
            throw new BusinessRuleException("e-document settings are incomplete: " + string.Join(", ", missing) + ".");
        }
    }

    /// <summary>An invoice whose e-document may already be at GİB cannot just be cancelled internally.</summary>
    private async Task EnsureNoLiveEDocumentAsync(Guid invoiceId, CancellationToken ct)
    {
        var doc = await _db.EDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.InvoiceId == invoiceId, ct);
        if (doc is not null && (doc.IsLive || (doc.Status == EDocumentStatus.Queued && doc.IsPrepared)))
        {
            throw new BusinessRuleException(doc.Type == EDocumentType.EArchive
                ? "The e-Arşiv invoice was sent. Cancel the e-Arşiv first."
                : "The e-Fatura was sent; cancel it through GİB (or issue a return invoice).");
        }

        if (doc is { Status: EDocumentStatus.Queued })
        {
            _db.EDocuments.Remove(await _db.EDocuments.SingleAsync(d => d.Id == doc.Id, ct)); // never left this system
        }
    }

    private static EDocumentResponse ToResponse(EDocument d, string? invoiceNumber) =>
        new(d.Id, d.InvoiceId, invoiceNumber, d.Ettn, d.Type, d.ProfileId, d.OfficialNumber, d.Status, d.ReceiverAlias, d.Attempts, d.NextAttemptAtUtc, d.LastError,
            d.SubmittedAtUtc, d.CompletedAtUtc, d.CancelRequestedAtUtc, d.CreatedAtUtc);
}
