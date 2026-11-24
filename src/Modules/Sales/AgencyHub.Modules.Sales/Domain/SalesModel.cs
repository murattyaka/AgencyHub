using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Sales.Domain;

internal enum ProductUnit
{
    Piece = 1,
    Hour = 2,
    Day = 3,
    Month = 4,
    Year = 5,
    Package = 6,
    Project = 7,
}

/// <summary>Billing period of a line (prepares recurring invoices, F4).</summary>
internal enum Recurrence
{
    None = 0,
    Monthly = 1,
    Yearly = 2,
}

internal enum QuoteStatus
{
    Draft = 1,
    Sent = 2,
    Accepted = 3,
    Rejected = 4,
    Superseded = 5,
}

internal static class Money
{
    /// <summary>Turkish invoicing practice: half away from zero, 2 decimals.</summary>
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static readonly int[] VatRates = [0, 1, 10, 20];

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>A product or service in the agency's catalog. Prices exclude VAT.</summary>
internal sealed class Product : Entity, ITenantOwned, IAuditableEntity
{
    public const int NameMaxLength = 200;
    public const int CodeMaxLength = 50;
    public const int DescriptionMaxLength = 1000;

    private Product()
    {
    }

    public Product(ProductValues values)
    {
        IsActive = true;
        Update(values);
    }

    public Guid AgencyId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Code { get; private set; }

    public string? Description { get; private set; }

    public ProductUnit Unit { get; private set; }

    /// <summary>Unit price excluding VAT.</summary>
    public decimal UnitPrice { get; private set; }

    public string Currency { get; private set; } = "TRY";

    public int VatRate { get; private set; }

    public Recurrence Recurrence { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(ProductValues values)
    {
        Name = values.Name.Trim();
        Code = Money.Clean(values.Code);
        Description = Money.Clean(values.Description);
        Unit = values.Unit;
        UnitPrice = Money.Round(values.UnitPrice);
        Currency = values.Currency.Trim().ToUpperInvariant();
        VatRate = values.VatRate;
        Recurrence = values.Recurrence;
        IsActive = values.IsActive;
    }
}

internal sealed record ProductValues(string Name, string? Code, string? Description, ProductUnit Unit, decimal UnitPrice, string Currency, int VatRate, Recurrence Recurrence, bool IsActive);

internal sealed record QuoteLineValues(Guid? ProductId, string Description, decimal Quantity, ProductUnit Unit, decimal UnitPrice, decimal DiscountPercent, int VatRate, Recurrence Recurrence);

internal sealed record QuoteHeader(
    Guid? OpportunityId,
    string Title,
    string? RecipientName,
    string? RecipientEmail,
    string Currency,
    DateOnly IssueDate,
    DateOnly ValidUntil,
    decimal DiscountPercent,
    string? Notes,
    string? Terms);

/// <summary>
/// A price quote for a client. Number + revision identify it ("TKL-2026-0001", revision 1 → "TKL-2026-0001-R1").
/// Only drafts can be edited; a sent quote is changed by creating a new revision.
/// </summary>
internal sealed class Quote : Entity, ITenantOwned, IAuditableEntity
{
    public const int TitleMaxLength = 200;
    public const int NumberMaxLength = 30;
    public const int NotesMaxLength = 2000;
    public const int TermsMaxLength = 4000;
    public const int ReasonMaxLength = 300;
    public const int MaxLines = 100;

    private readonly List<QuoteLine> _lines = [];

    private Quote()
    {
    }

    public Quote(string number, int revision, Guid clientId, QuoteHeader header)
    {
        Number = number;
        Revision = revision;
        ClientId = clientId;
        Status = QuoteStatus.Draft;
        SetHeader(header);
    }

    public Guid AgencyId { get; private set; }

    public string Number { get; private set; } = string.Empty;

    public int Revision { get; private set; }

    /// <summary>Reference to the Client module (no database foreign key across schemas).</summary>
    public Guid ClientId { get; private set; }

    /// <summary>Reference to a CRM opportunity of the same client.</summary>
    public Guid? OpportunityId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    /// <summary>Recipient snapshot (personal data – KVKK).</summary>
    public string? RecipientName { get; private set; }

    public string? RecipientEmail { get; private set; }

    public string Currency { get; private set; } = "TRY";

    public DateOnly IssueDate { get; private set; }

    public DateOnly ValidUntil { get; private set; }

    /// <summary>General discount applied after line discounts, 0–100.</summary>
    public decimal DiscountPercent { get; private set; }

    public string? Notes { get; private set; }

    public string? Terms { get; private set; }

    public QuoteStatus Status { get; private set; }

    /// <summary>Status before a newer revision replaced this one (restored if that revision draft is deleted).</summary>
    public QuoteStatus? SupersededFromStatus { get; private set; }

    /// <summary>Sum of line amounts after line discounts, before the general discount.</summary>
    public decimal Subtotal { get; private set; }

    public decimal DiscountTotal { get; private set; }

    public decimal VatTotal { get; private set; }

    public decimal GrandTotal { get; private set; }

    public DateTimeOffset? SentAtUtc { get; private set; }

    public DateTimeOffset? DecidedAtUtc { get; private set; }

    public string? DecisionNote { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public IReadOnlyList<QuoteLine> Lines => _lines;

    /// <summary>Net total (excluding VAT) after all discounts.</summary>
    public decimal NetTotal => Subtotal - DiscountTotal;

    public string DisplayNumber => Revision == 0 ? Number : $"{Number}-R{Revision}";

    public bool IsExpired(DateOnly today) => Status == QuoteStatus.Sent && ValidUntil < today;

    public void SetHeader(QuoteHeader header)
    {
        EnsureDraft();
        if (header.ValidUntil < header.IssueDate)
        {
            throw new InvalidOperationException("The validity date cannot be before the issue date.");
        }

        OpportunityId = header.OpportunityId;
        Title = header.Title.Trim();
        RecipientName = Money.Clean(header.RecipientName);
        RecipientEmail = Money.Clean(header.RecipientEmail);
        Currency = header.Currency.Trim().ToUpperInvariant();
        IssueDate = header.IssueDate;
        ValidUntil = header.ValidUntil;
        DiscountPercent = Math.Clamp(header.DiscountPercent, 0, 100);
        Notes = Money.Clean(header.Notes);
        Terms = Money.Clean(header.Terms);
        Recalculate();
    }

    public void ReplaceLines(IReadOnlyList<QuoteLineValues> lines)
    {
        EnsureDraft();
        if (lines.Count > MaxLines)
        {
            throw new InvalidOperationException($"A quote can have at most {MaxLines} lines.");
        }

        _lines.Clear();
        for (var i = 0; i < lines.Count; i++)
        {
            _lines.Add(new QuoteLine(i + 1, lines[i])); // QuoteId is set by EF relationship fix-up
        }

        Recalculate();
    }

    /// <summary>
    /// Line net = round(qty × price × (1 − line discount)). The general discount is spread over the lines, and VAT is
    /// computed per line on the discounted amount (so the VAT breakdown matches the invoice later).
    /// </summary>
    public void Recalculate()
    {
        decimal subtotal = 0, discount = 0, vat = 0;
        foreach (var line in _lines)
        {
            line.Calculate(DiscountPercent);
            subtotal += line.NetAmount;
            discount += line.NetAmount - line.DiscountedAmount;
            vat += line.VatAmount;
        }

        Subtotal = subtotal;
        DiscountTotal = discount;
        VatTotal = vat;
        GrandTotal = subtotal - discount + vat;
    }

    public void MarkSent(DateTimeOffset now)
    {
        EnsureDraft();
        if (_lines.Count == 0)
        {
            throw new InvalidOperationException("A quote without lines cannot be sent.");
        }

        Status = QuoteStatus.Sent;
        SentAtUtc = now;
    }

    public void Accept(string? note, DateTimeOffset now) => Decide(QuoteStatus.Accepted, note, now);

    public void Reject(string reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new InvalidOperationException("A reason is required to reject a quote.");
        }

        Decide(QuoteStatus.Rejected, reason, now);
    }

    /// <summary>Copies a sent or rejected quote into a new draft revision; this one becomes superseded.</summary>
    public Quote CreateRevision(DateOnly issueDate, DateOnly validUntil)
    {
        if (Status is not (QuoteStatus.Sent or QuoteStatus.Rejected))
        {
            throw new InvalidOperationException("Only sent or rejected quotes can be revised.");
        }

        var revision = new Quote(Number, Revision + 1, ClientId,
            new QuoteHeader(OpportunityId, Title, RecipientName, RecipientEmail, Currency, issueDate, validUntil < issueDate ? issueDate : validUntil, DiscountPercent, Notes, Terms));
        revision.ReplaceLines(_lines.OrderBy(l => l.SortOrder).Select(l => l.ToValues()).ToList());
        SupersededFromStatus = Status;
        Status = QuoteStatus.Superseded;
        return revision;
    }

    /// <summary>Undoes <see cref="CreateRevision"/> when the newer draft is deleted.</summary>
    public void RestoreFromSuperseded()
    {
        if (Status == QuoteStatus.Superseded && SupersededFromStatus is { } previous)
        {
            Status = previous;
            SupersededFromStatus = null;
        }
    }

    private void Decide(QuoteStatus status, string? note, DateTimeOffset now)
    {
        if (Status != QuoteStatus.Sent)
        {
            throw new InvalidOperationException("Only sent quotes can be accepted or rejected.");
        }

        Status = status;
        DecidedAtUtc = now;
        DecisionNote = Money.Clean(note) is { } n ? (n.Length <= ReasonMaxLength ? n : n[..ReasonMaxLength]) : null;
    }

    private void EnsureDraft()
    {
        if (Status != QuoteStatus.Draft)
        {
            throw new InvalidOperationException("Only draft quotes can be changed. Create a revision instead.");
        }
    }
}

/// <summary>One line of a quote. Product data is copied (snapshot) so later catalog changes do not alter sent quotes.</summary>
internal sealed class QuoteLine : Entity, ITenantOwned
{
    public const int DescriptionMaxLength = 500;

    private QuoteLine()
    {
    }

    public QuoteLine(int sortOrder, QuoteLineValues values)
    {
        SortOrder = sortOrder;
        ProductId = values.ProductId;
        Description = values.Description.Trim();
        Quantity = values.Quantity;
        Unit = values.Unit;
        UnitPrice = Money.Round(values.UnitPrice);
        DiscountPercent = Math.Clamp(values.DiscountPercent, 0, 100);
        VatRate = values.VatRate;
        Recurrence = values.Recurrence;
    }

    public Guid AgencyId { get; private set; }

    public Guid QuoteId { get; private set; }

    public int SortOrder { get; private set; }

    public Guid? ProductId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public decimal Quantity { get; private set; }

    public ProductUnit Unit { get; private set; }

    public decimal UnitPrice { get; private set; }

    public decimal DiscountPercent { get; private set; }

    public int VatRate { get; private set; }

    public Recurrence Recurrence { get; private set; }

    /// <summary>After the line discount, before the general discount.</summary>
    public decimal NetAmount { get; private set; }

    /// <summary>After the general discount (VAT base).</summary>
    public decimal DiscountedAmount { get; private set; }

    public decimal VatAmount { get; private set; }

    public void Calculate(decimal generalDiscountPercent)
    {
        NetAmount = Money.Round(Quantity * UnitPrice * (1 - (DiscountPercent / 100m)));
        DiscountedAmount = Money.Round(NetAmount * (1 - (generalDiscountPercent / 100m)));
        VatAmount = Money.Round(DiscountedAmount * VatRate / 100m);
    }

    public QuoteLineValues ToValues() => new(ProductId, Description, Quantity, Unit, UnitPrice, DiscountPercent, VatRate, Recurrence);
}

/// <summary>Per-agency, per-year quote number sequence (optimistic concurrency).</summary>
internal sealed class QuoteCounter : Entity, ITenantOwned
{
    private QuoteCounter()
    {
    }

    public QuoteCounter(int year)
    {
        Year = year;
    }

    public Guid AgencyId { get; private set; }

    public int Year { get; private set; }

    public int LastNumber { get; private set; }

    public byte[] Version { get; private set; } = [];

    public int Next() => ++LastNumber;
}

/// <summary>Quote defaults of an agency (one row per agency).</summary>
internal sealed class SalesSettings : Entity, ITenantOwned, IAuditableEntity
{
    public const string DefaultPrefix = "TKL";
    public const int DefaultValidity = 30;

    private SalesSettings()
    {
    }

    public SalesSettings(string quotePrefix, int validityDays, string? defaultTerms)
    {
        Update(quotePrefix, validityDays, defaultTerms);
    }

    public Guid AgencyId { get; private set; }

    public string QuotePrefix { get; private set; } = DefaultPrefix;

    public int ValidityDays { get; private set; } = DefaultValidity;

    public string? DefaultTerms { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(string quotePrefix, int validityDays, string? defaultTerms)
    {
        QuotePrefix = quotePrefix.Trim().ToUpperInvariant();
        ValidityDays = validityDays;
        DefaultTerms = Money.Clean(defaultTerms);
    }
}
