using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Crm.Domain;

internal enum LeadSource
{
    Website = 1,
    Referral = 2,
    Phone = 3,
    Email = 4,
    SocialMedia = 5,
    Event = 6,
    Other = 7,
}

internal enum LeadStatus
{
    New = 1,
    Contacted = 2,
    Qualified = 3,
    Converted = 4,
    Lost = 5,
}

internal enum OpportunityStage
{
    Discovery = 1,
    NeedsAnalysis = 2,
    Proposal = 3,
    Negotiation = 4,
    Won = 5,
    Lost = 6,
}

internal enum ActivityType
{
    Call = 1,
    Meeting = 2,
    Email = 3,
    Note = 4,
    Task = 5,
}

/// <summary>A potential customer that is not a client yet. Converting it creates a client (and optionally an opportunity).</summary>
internal sealed class Lead : Entity, ITenantOwned, IAuditableEntity
{
    public const int NameMaxLength = 100;
    public const int CompanyMaxLength = 200;
    public const int EmailMaxLength = 256;
    public const int PhoneMaxLength = 30;
    public const int NotesMaxLength = 2000;
    public const int ReasonMaxLength = 300;

    private Lead()
    {
    }

    public Lead(LeadValues values)
    {
        Status = LeadStatus.New;
        Update(values);
    }

    public Guid AgencyId { get; private set; }

    /// <summary>Contact person (personal data – KVKK).</summary>
    public string Name { get; private set; } = string.Empty;

    public string? Company { get; private set; }

    public string? Email { get; private set; }

    public string? Phone { get; private set; }

    public LeadSource Source { get; private set; }

    public LeadStatus Status { get; private set; }

    public Guid? OwnerUserId { get; private set; }

    public decimal? EstimatedValue { get; private set; }

    public string? Notes { get; private set; }

    public string? LostReason { get; private set; }

    public Guid? ConvertedClientId { get; private set; }

    public Guid? ConvertedOpportunityId { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsClosed => Status is LeadStatus.Converted or LeadStatus.Lost;

    /// <summary>Display name of the future client: the company, or the person when there is no company.</summary>
    public string ClientName => Company ?? Name;

    public void Update(LeadValues values)
    {
        EnsureOpen();
        Name = values.Name.Trim();
        Company = Clean(values.Company);
        Email = Clean(values.Email);
        Phone = Clean(values.Phone);
        Source = values.Source;
        OwnerUserId = values.OwnerUserId;
        EstimatedValue = values.EstimatedValue;
        Notes = Clean(values.Notes);
        if (values.Status is LeadStatus.New or LeadStatus.Contacted or LeadStatus.Qualified)
        {
            Status = values.Status;
        }
    }

    public void MarkConverted(Guid clientId, Guid? opportunityId, DateTimeOffset now)
    {
        EnsureOpen();
        Status = LeadStatus.Converted;
        ConvertedClientId = clientId;
        ConvertedOpportunityId = opportunityId;
        ClosedAtUtc = now;
    }

    public void MarkLost(string reason, DateTimeOffset now)
    {
        EnsureOpen();
        Status = LeadStatus.Lost;
        LostReason = Cut(reason.Trim(), ReasonMaxLength);
        ClosedAtUtc = now;
    }

    public void Reopen()
    {
        if (Status != LeadStatus.Lost)
        {
            throw new InvalidOperationException("Only lost leads can be reopened.");
        }

        Status = LeadStatus.Contacted;
        LostReason = null;
        ClosedAtUtc = null;
    }

    private void EnsureOpen()
    {
        if (IsClosed)
        {
            throw new InvalidOperationException("The lead is already closed.");
        }
    }

    internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

internal sealed record LeadValues(
    string Name,
    string? Company,
    string? Email,
    string? Phone,
    LeadSource Source,
    LeadStatus Status,
    Guid? OwnerUserId,
    decimal? EstimatedValue,
    string? Notes);

/// <summary>A potential sale to a client, moving through the pipeline stages.</summary>
internal sealed class Opportunity : Entity, ITenantOwned, IAuditableEntity
{
    public const int TitleMaxLength = 200;
    public const int NotesMaxLength = 2000;

    private Opportunity()
    {
    }

    public Opportunity(Guid clientId, string title, decimal amount, string currency, Guid? ownerUserId, DateOnly? expectedCloseDate, string? notes, Guid? sourceLeadId)
    {
        ClientId = clientId;
        SourceLeadId = sourceLeadId;
        Stage = OpportunityStage.Discovery;
        Probability = DefaultProbability(OpportunityStage.Discovery);
        Update(title, amount, currency, ownerUserId, expectedCloseDate, notes, Probability);
    }

    public Guid AgencyId { get; private set; }

    /// <summary>Reference to the Client module (no database foreign key across module schemas).</summary>
    public Guid ClientId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public OpportunityStage Stage { get; private set; }

    public decimal Amount { get; private set; }

    /// <summary>ISO 4217 code; TRY by default.</summary>
    public string Currency { get; private set; } = "TRY";

    /// <summary>0–100. Defaults per stage, can be overridden while the opportunity is open.</summary>
    public int Probability { get; private set; }

    public DateOnly? ExpectedCloseDate { get; private set; }

    public Guid? OwnerUserId { get; private set; }

    public string? Notes { get; private set; }

    public string? LostReason { get; private set; }

    public Guid? SourceLeadId { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsClosed => Stage is OpportunityStage.Won or OpportunityStage.Lost;

    /// <summary>Amount × probability: the expected value used for the pipeline forecast.</summary>
    public decimal WeightedAmount => Math.Round(Amount * Probability / 100m, 2);

    public static int DefaultProbability(OpportunityStage stage) => stage switch
    {
        OpportunityStage.Discovery => 10,
        OpportunityStage.NeedsAnalysis => 25,
        OpportunityStage.Proposal => 50,
        OpportunityStage.Negotiation => 75,
        OpportunityStage.Won => 100,
        _ => 0,
    };

    public void Update(string title, decimal amount, string currency, Guid? ownerUserId, DateOnly? expectedCloseDate, string? notes, int? probability)
    {
        Title = title.Trim();
        Amount = amount;
        Currency = currency.Trim().ToUpperInvariant();
        OwnerUserId = ownerUserId;
        ExpectedCloseDate = expectedCloseDate;
        Notes = Lead.Clean(notes);
        if (!IsClosed && probability is { } p)
        {
            Probability = Math.Clamp(p, 0, 100);
        }
    }

    /// <returns>True when the stage actually changed.</returns>
    public bool MoveTo(OpportunityStage stage, string? lostReason, DateTimeOffset now)
    {
        if (stage == Stage)
        {
            return false;
        }

        if (stage == OpportunityStage.Lost && string.IsNullOrWhiteSpace(lostReason))
        {
            throw new InvalidOperationException("A reason is required to mark an opportunity as lost.");
        }

        Stage = stage;
        Probability = DefaultProbability(stage);
        LostReason = stage == OpportunityStage.Lost ? Lead.Cut(lostReason!.Trim(), Lead.ReasonMaxLength) : null;
        ClosedAtUtc = IsClosed ? now : null; // moving a closed deal back into the pipeline reopens it
        return true;
    }
}

/// <summary>A logged interaction or a planned follow-up, attached to a lead, an opportunity and/or a client.</summary>
internal sealed class Activity : Entity, ITenantOwned, IAuditableEntity
{
    public const int SubjectMaxLength = 200;
    public const int BodyMaxLength = 4000;

    private Activity()
    {
    }

    public Activity(ActivityType type, string subject, string? body, DateTimeOffset? dueAtUtc, bool completed, Guid? ownerUserId, Guid? leadId, Guid? opportunityId, Guid? clientId, Guid? contactId, DateTimeOffset now)
    {
        Type = type;
        LeadId = leadId;
        OpportunityId = opportunityId;
        ClientId = clientId;
        ContactId = contactId;
        Update(subject, body, dueAtUtc, ownerUserId);
        if (completed)
        {
            Complete(now);
        }
    }

    public Guid AgencyId { get; private set; }

    public ActivityType Type { get; private set; }

    public string Subject { get; private set; } = string.Empty;

    public string? Body { get; private set; }

    /// <summary>When the follow-up is due (null for a plain log entry).</summary>
    public DateTimeOffset? DueAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public Guid? OwnerUserId { get; private set; }

    public Guid? LeadId { get; private set; }

    public Guid? OpportunityId { get; private set; }

    public Guid? ClientId { get; private set; }

    public Guid? ContactId { get; private set; }

    /// <summary>Set for activities created by automations (unique per agency), so a trigger never creates duplicates.</summary>
    public string? SourceKey { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public bool IsOpen => CompletedAtUtc is null && DueAtUtc is not null;

    public const int SourceKeyMaxLength = 100;

    public void MarkAutomated(string sourceKey) => SourceKey = sourceKey.Length <= SourceKeyMaxLength ? sourceKey : sourceKey[..SourceKeyMaxLength];

    public bool IsOverdue(DateTimeOffset now) => IsOpen && DueAtUtc < now;

    public void Update(string subject, string? body, DateTimeOffset? dueAtUtc, Guid? ownerUserId)
    {
        Subject = subject.Trim();
        Body = Lead.Clean(body);
        DueAtUtc = dueAtUtc;
        OwnerUserId = ownerUserId;
    }

    public void Complete(DateTimeOffset now) => CompletedAtUtc ??= now;

    /// <summary>Keeps the history of a converted lead on the new client.</summary>
    public void AttachToClient(Guid clientId, Guid? opportunityId)
    {
        ClientId ??= clientId;
        OpportunityId ??= opportunityId;
    }
}

/// <summary>A person at a client (personal data – KVKK).</summary>
internal sealed class Contact : Entity, ITenantOwned, IAuditableEntity
{
    public const int NameMaxLength = 100;
    public const int TitleMaxLength = 100;
    public const int NotesMaxLength = 1000;

    private Contact()
    {
    }

    public Contact(Guid clientId, string fullName, string? title, string? email, string? phone, bool isPrimary, string? notes)
    {
        ClientId = clientId;
        Update(fullName, title, email, phone, isPrimary, notes);
    }

    public Guid AgencyId { get; private set; }

    public Guid ClientId { get; private set; }

    public string FullName { get; private set; } = string.Empty;

    public string? Title { get; private set; }

    public string? Email { get; private set; }

    public string? Phone { get; private set; }

    public bool IsPrimary { get; private set; }

    public string? Notes { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(string fullName, string? title, string? email, string? phone, bool isPrimary, string? notes)
    {
        FullName = fullName.Trim();
        Title = Lead.Clean(title);
        Email = Lead.Clean(email);
        Phone = Lead.Clean(phone);
        IsPrimary = isPrimary;
        Notes = Lead.Clean(notes);
    }

    public void ClearPrimary() => IsPrimary = false;
}
