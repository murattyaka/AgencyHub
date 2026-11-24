using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Finance.Domain;

/// <summary>GİB private integrator behind the e-document adapter. Only the simulator exists until a provider is chosen (P-16).</summary>
internal enum EInvoiceProviderKind
{
    Simulator = 1,
}

/// <summary>e-Fatura (recipient is a registered e-invoice user) or e-Arşiv (everyone else).</summary>
internal enum EDocumentType
{
    EInvoice = 1,
    EArchive = 2,
}

/// <summary>UBL-TR ProfileID. e-Arşiv always uses EARSIVFATURA.</summary>
internal enum EInvoiceProfile
{
    Basic = 1,
    Commercial = 2,
}

internal enum EDocumentStatus
{
    /// <summary>Waiting for the Worker (first attempt or retry after a temporary error).</summary>
    Queued = 1,

    /// <summary>The integrator accepted the document; waiting for GİB / the recipient.</summary>
    Submitted = 2,

    /// <summary>Final: delivered to the recipient (e-Fatura TEMEL) or reported (e-Arşiv).</summary>
    Delivered = 3,

    /// <summary>Final: the recipient accepted a commercial invoice.</summary>
    Accepted = 4,

    /// <summary>Final: the recipient rejected a commercial invoice, or GİB rejected the document.</summary>
    Rejected = 5,

    /// <summary>Permanent error (invalid data or credentials, or too many attempts). Can be retried after fixing the cause.</summary>
    Failed = 6,

    /// <summary>e-Arşiv cancelled at the integrator.</summary>
    Cancelled = 7,
}

internal sealed record SellerInfo(string LegalName, string TaxNumber, string TaxOffice, string Address, string? District, string City, string? Email, string? Phone);

/// <summary>
/// e-document settings of an agency: its own integrator account (secret encrypted with Data Protection, never returned)
/// and the seller data printed on every UBL document.
/// </summary>
internal sealed class EInvoiceSettings : Entity, ITenantOwned, IAuditableEntity
{
    public const int PrefixLength = 3;

    private EInvoiceSettings()
    {
    }

    public EInvoiceSettings(EInvoiceProviderKind provider)
    {
        Provider = provider;
    }

    public Guid AgencyId { get; private set; }

    public EInvoiceProviderKind Provider { get; private set; }

    public bool IsEnabled { get; private set; }

    public string? Username { get; private set; }

    /// <summary>Password or API key, Data Protection ciphertext.</summary>
    public string? ProtectedSecret { get; private set; }

    /// <summary>Sender mailbox label (GB alias) at the integrator, if it needs one.</summary>
    public string? SenderAlias { get; private set; }

    public string? SellerLegalName { get; private set; }

    public string? SellerTaxNumber { get; private set; }

    public string? SellerTaxOffice { get; private set; }

    public string? SellerAddress { get; private set; }

    public string? SellerDistrict { get; private set; }

    public string? SellerCity { get; private set; }

    public string? SellerEmail { get; private set; }

    public string? SellerPhone { get; private set; }

    /// <summary>3-character GİB series of e-invoices, e.g. "AGF" → AGF2026000000001.</summary>
    public string EInvoicePrefix { get; private set; } = "EFT";

    public string EArchivePrefix { get; private set; } = "EAR";

    public EInvoiceProfile DefaultProfile { get; private set; } = EInvoiceProfile.Basic;

    /// <summary>Queue the e-document automatically when an invoice is issued.</summary>
    public bool AutoSendOnIssue { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool HasSecret => !string.IsNullOrEmpty(ProtectedSecret);

    public SellerInfo? Seller =>
        SellerLegalName is { } name && SellerTaxNumber is { } vkn && SellerTaxOffice is { } office && SellerAddress is { } address && SellerCity is { } city
            ? new SellerInfo(name, vkn, office, address, SellerDistrict, city, SellerEmail, SellerPhone)
            : null;

    /// <summary>What is still missing before documents can be sent (empty = ready).</summary>
    public IReadOnlyList<string> MissingForSending()
    {
        var missing = new List<string>();
        if (!IsEnabled)
        {
            missing.Add("e-document sending is disabled");
        }

        if (string.IsNullOrEmpty(Username) || !HasSecret)
        {
            missing.Add("integrator credentials");
        }

        if (Seller is null)
        {
            missing.Add("seller details (legal name, tax number, tax office, address, city)");
        }

        return missing;
    }

    public void Update(EInvoiceProviderKind provider, bool isEnabled, string? username, string? senderAlias, SellerInfo seller, string eInvoicePrefix, string eArchivePrefix, EInvoiceProfile profile, bool autoSend)
    {
        if (string.Equals(eInvoicePrefix, eArchivePrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("e-Fatura and e-Arşiv series must differ.");
        }

        Provider = provider;
        IsEnabled = isEnabled;
        Username = Money.Clean(username);
        SenderAlias = Money.Clean(senderAlias);
        SellerLegalName = Money.Clean(seller.LegalName);
        SellerTaxNumber = Money.Clean(seller.TaxNumber);
        SellerTaxOffice = Money.Clean(seller.TaxOffice);
        SellerAddress = Money.Clean(seller.Address);
        SellerDistrict = Money.Clean(seller.District);
        SellerCity = Money.Clean(seller.City);
        SellerEmail = Money.Clean(seller.Email);
        SellerPhone = Money.Clean(seller.Phone);
        EInvoicePrefix = eInvoicePrefix.Trim().ToUpperInvariant();
        EArchivePrefix = eArchivePrefix.Trim().ToUpperInvariant();
        DefaultProfile = profile;
        AutoSendOnIssue = autoSend;
    }

    /// <summary>Null keeps the stored secret (the API never returns it, so a form cannot echo it back).</summary>
    public void SetProtectedSecret(string? protectedSecret)
    {
        if (protectedSecret is not null)
        {
            ProtectedSecret = protectedSecret;
        }
    }

    public void ClearSecret() => ProtectedSecret = null;

    /// <summary>GİB number: 3-character series + year + 9-digit sequence (16 characters).</summary>
    public static string FormatOfficialNumber(string prefix, int year, int sequence) => $"{prefix}{year}{sequence:D9}";
}

/// <summary>
/// The e-Fatura / e-Arşiv submission of one issued invoice. The type, official number and UBL are fixed at the first
/// send and kept across retries, so a retried document never gets a second number. The stored UBL is the archive copy.
/// </summary>
internal sealed class EDocument : Entity, ITenantOwned, IAuditableEntity
{
    public const int ErrorMaxLength = 1000;
    public const int MaxAttempts = 8;

    private static readonly TimeSpan[] Backoff =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1), TimeSpan.FromHours(2), TimeSpan.FromHours(4),
    ];

    private EDocument()
    {
    }

    public EDocument(Guid invoiceId, Guid ettn, DateTimeOffset now)
    {
        InvoiceId = invoiceId;
        Ettn = ettn;
        Status = EDocumentStatus.Queued;
        NextAttemptAtUtc = now;
    }

    public Guid AgencyId { get; private set; }

    public Guid InvoiceId { get; private set; }

    /// <summary>ETTN (UBL UUID), fixed for the life of the document.</summary>
    public Guid Ettn { get; private set; }

    public EDocumentType? Type { get; private set; }

    public string? ProfileId { get; private set; }

    public string? ReceiverAlias { get; private set; }

    public string? OfficialNumber { get; private set; }

    public EDocumentStatus Status { get; private set; }

    public string? ProviderReference { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset? NextAttemptAtUtc { get; private set; }

    public string? LastError { get; private set; }

    public string? Xml { get; private set; }

    public DateTimeOffset? SubmittedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public byte[] Version { get; private set; } = [];

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsFinal => Status is EDocumentStatus.Delivered or EDocumentStatus.Accepted or EDocumentStatus.Rejected or EDocumentStatus.Cancelled;

    /// <summary>True when GİB/the recipient may already have the document (the invoice then cannot simply be cancelled).</summary>
    public bool IsLive => Status is EDocumentStatus.Submitted or EDocumentStatus.Delivered or EDocumentStatus.Accepted;

    public bool IsPrepared => Type is not null && OfficialNumber is not null && Xml is not null;

    /// <summary>Fixes type, number and UBL at the first attempt.</summary>
    public void Prepare(EDocumentType type, string profileId, string? receiverAlias, string officialNumber, string xml)
    {
        if (IsPrepared)
        {
            throw new InvalidOperationException("The e-document is already prepared.");
        }

        Type = type;
        ProfileId = profileId;
        ReceiverAlias = receiverAlias;
        OfficialNumber = officialNumber;
        Xml = xml;
    }

    public void MarkSubmitted(string? providerReference, string? officialNumber, DateTimeOffset now)
    {
        Attempts++;
        Status = EDocumentStatus.Submitted;
        ProviderReference = providerReference;
        OfficialNumber = officialNumber ?? OfficialNumber; // an integrator that numbers documents itself wins
        SubmittedAtUtc = now;
        LastError = null;
        NextAttemptAtUtc = now.AddMinutes(5); // status poll
    }

    /// <summary>Temporary problem (network, integrator down): retry with backoff, then give up.</summary>
    public void MarkTemporaryError(string error, DateTimeOffset now)
    {
        Attempts++;
        LastError = Trim(error);
        if (Attempts >= MaxAttempts)
        {
            Status = EDocumentStatus.Failed;
            NextAttemptAtUtc = null;
            return;
        }

        Status = EDocumentStatus.Queued;
        NextAttemptAtUtc = now + Backoff[Math.Min(Attempts - 1, Backoff.Length - 1)];
    }

    public void MarkFailed(string error)
    {
        Attempts++;
        Status = EDocumentStatus.Failed;
        LastError = Trim(error);
        NextAttemptAtUtc = null;
    }

    /// <summary>Applies a polled status; non-final results schedule the next poll.</summary>
    public void ApplyStatus(EDocumentStatus status, string? message, DateTimeOffset now)
    {
        if (Status != EDocumentStatus.Submitted)
        {
            return;
        }

        if (status is EDocumentStatus.Delivered or EDocumentStatus.Accepted or EDocumentStatus.Rejected)
        {
            Status = status;
            CompletedAtUtc = now;
            NextAttemptAtUtc = null;
            LastError = status == EDocumentStatus.Rejected ? Trim(message ?? "Rejected") : null;
            return;
        }

        // Stop polling after a week; the user can still see the last state at the integrator.
        NextAttemptAtUtc = SubmittedAtUtc is { } submitted && now - submitted > TimeSpan.FromDays(7) ? null : now.AddMinutes(10);
    }

    /// <summary>Sends a failed document again (same number and ETTN).</summary>
    public void Retry(DateTimeOffset now)
    {
        if (Status != EDocumentStatus.Failed)
        {
            throw new InvalidOperationException("Only failed e-documents can be retried.");
        }

        Status = EDocumentStatus.Queued;
        Attempts = 0;
        NextAttemptAtUtc = now;
    }

    /// <summary>Set when a user asked to cancel a sent e-Arşiv; the Worker performs it at the integrator.</summary>
    public DateTimeOffset? CancelRequestedAtUtc { get; private set; }

    public void RequestCancel(DateTimeOffset now)
    {
        if (Type != EDocumentType.EArchive || !IsLive)
        {
            throw new InvalidOperationException("Only sent e-Arşiv documents can be cancelled here; e-Fatura cancellations go through GİB.");
        }

        CancelRequestedAtUtc ??= now;
        NextAttemptAtUtc = now;
    }

    public void MarkCancelled(DateTimeOffset now)
    {
        Status = EDocumentStatus.Cancelled;
        CompletedAtUtc = now;
        NextAttemptAtUtc = null;
        LastError = null;
    }

    public void CancelFailed(string error, DateTimeOffset now)
    {
        LastError = Trim("Cancellation failed: " + error);
        NextAttemptAtUtc = now.AddMinutes(15);
    }

    private static string Trim(string value) => value.Length <= ErrorMaxLength ? value : value[..ErrorMaxLength];
}
