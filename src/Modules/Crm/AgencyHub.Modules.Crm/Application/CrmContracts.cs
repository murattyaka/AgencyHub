using AgencyHub.Modules.Crm.Domain;
using FluentValidation;

namespace AgencyHub.Modules.Crm.Application;

// ---- Requests --------------------------------------------------------------------------------------

internal sealed record LeadRequest(
    string Name,
    string? Company,
    string? Email,
    string? Phone,
    LeadSource Source,
    LeadStatus Status,
    Guid? OwnerUserId,
    decimal? EstimatedValue,
    string? Notes);

/// <param name="ExistingClientId">Attach the lead to an existing client instead of creating a new one.</param>
/// <param name="CreateOpportunity">Also open an opportunity for the (new or existing) client.</param>
/// <param name="OpportunityTitle">Defaults to "&lt;client&gt; – yeni iş".</param>
/// <param name="Amount">Defaults to the lead's estimated value.</param>
internal sealed record ConvertLeadRequest(Guid? ExistingClientId, bool CreateOpportunity, string? OpportunityTitle, decimal? Amount);

internal sealed record ReasonRequest(string Reason);

internal sealed record OpportunityRequest(
    Guid ClientId,
    string Title,
    decimal Amount,
    string? Currency,
    Guid? OwnerUserId,
    DateOnly? ExpectedCloseDate,
    string? Notes,
    int? Probability);

internal sealed record StageRequest(OpportunityStage Stage, string? LostReason);

internal sealed record ActivityRequest(
    ActivityType Type,
    string Subject,
    string? Body,
    DateTimeOffset? DueAtUtc,
    bool Completed,
    Guid? OwnerUserId,
    Guid? LeadId,
    Guid? OpportunityId,
    Guid? ClientId,
    Guid? ContactId);

internal sealed record ContactRequest(Guid ClientId, string FullName, string? Title, string? Email, string? Phone, bool IsPrimary, string? Notes);

internal sealed record LeadListQuery(int? Page, int? PageSize, LeadStatus? Status, Guid? OwnerId, bool? IncludeClosed, string? Search);

internal sealed record OpportunityListQuery(int? Page, int? PageSize, OpportunityStage? Stage, Guid? ClientId, Guid? OwnerId, bool? IncludeClosed, string? Search);

/// <summary>View: open (all planned, not done) · overdue · today · upcoming · log (everything, newest first).</summary>
internal sealed record ActivityListQuery(int? Page, int? PageSize, string? View, Guid? LeadId, Guid? OpportunityId, Guid? ClientId, bool? Mine);

// ---- Responses -------------------------------------------------------------------------------------

internal sealed record LeadResponse(
    Guid Id,
    string Name,
    string? Company,
    string? Email,
    string? Phone,
    LeadSource Source,
    LeadStatus Status,
    Guid? OwnerUserId,
    string? OwnerName,
    decimal? EstimatedValue,
    string? Notes,
    string? LostReason,
    Guid? ConvertedClientId,
    Guid? ConvertedOpportunityId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ClosedAtUtc);

internal sealed record ConvertLeadResponse(Guid ClientId, Guid? OpportunityId, Guid? ContactId);

internal sealed record OpportunityResponse(
    Guid Id,
    Guid ClientId,
    string? ClientName,
    string Title,
    OpportunityStage Stage,
    decimal Amount,
    string Currency,
    int Probability,
    decimal WeightedAmount,
    DateOnly? ExpectedCloseDate,
    bool IsOverdue,
    Guid? OwnerUserId,
    string? OwnerName,
    string? Notes,
    string? LostReason,
    Guid? SourceLeadId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ClosedAtUtc);

internal sealed record MoneyTotal(string Currency, decimal Amount);

internal sealed record PipelineStage(OpportunityStage Stage, int Count, IReadOnlyList<MoneyTotal> Amount, IReadOnlyList<MoneyTotal> Weighted, IReadOnlyList<OpportunityResponse> Items);

internal sealed record PipelineResponse(
    IReadOnlyList<PipelineStage> Stages,
    IReadOnlyList<MoneyTotal> OpenAmount,
    IReadOnlyList<MoneyTotal> WeightedAmount,
    int WonThisMonth,
    IReadOnlyList<MoneyTotal> WonAmountThisMonth,
    int LostThisMonth,
    int? WinRatePercent);

internal sealed record ActivityResponse(
    Guid Id,
    ActivityType Type,
    string Subject,
    string? Body,
    DateTimeOffset? DueAtUtc,
    DateTimeOffset? CompletedAtUtc,
    bool IsOverdue,
    Guid? OwnerUserId,
    string? OwnerName,
    Guid? LeadId,
    string? LeadName,
    Guid? OpportunityId,
    string? OpportunityTitle,
    Guid? ClientId,
    string? ClientName,
    Guid? ContactId,
    string? ContactName,
    DateTimeOffset CreatedAtUtc);

internal sealed record ContactResponse(Guid Id, Guid ClientId, string FullName, string? Title, string? Email, string? Phone, bool IsPrimary, string? Notes);

internal sealed record CrmSummaryResponse(
    int OpenLeads,
    int NewLeadsThisMonth,
    int OpenOpportunities,
    IReadOnlyList<MoneyTotal> PipelineAmount,
    IReadOnlyList<MoneyTotal> WeightedAmount,
    int WonThisMonth,
    IReadOnlyList<MoneyTotal> WonAmountThisMonth,
    int OverdueActivities,
    int TodayActivities,
    int MyOpenActivities);

internal sealed record ClientProjectInfo(Guid Id, string Name, string Status, IReadOnlyList<ClientWebsiteInfo> Websites);

internal sealed record ClientWebsiteInfo(Guid Id, string Name, string Url, int OpenActions, int CriticalOrHighActions);

internal sealed record ClientOverviewResponse(
    Guid Id,
    string Name,
    string? ContactName,
    string? ContactEmail,
    string? Notes,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<ContactResponse> Contacts,
    IReadOnlyList<OpportunityResponse> Opportunities,
    IReadOnlyList<ActivityResponse> RecentActivities,
    IReadOnlyList<ActivityResponse> OpenActivities,
    IReadOnlyList<ClientProjectInfo> Projects,
    IReadOnlyList<MoneyTotal> OpenPipeline,
    IReadOnlyList<MoneyTotal> WonTotal);

internal sealed record AssignableUser(Guid UserId, string DisplayName);

// ---- Validators ------------------------------------------------------------------------------------

internal sealed class LeadRequestValidator : AbstractValidator<LeadRequest>
{
    public LeadRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Lead.NameMaxLength);
        RuleFor(x => x.Company).MaximumLength(Lead.CompanyMaxLength);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(Lead.EmailMaxLength).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).MaximumLength(Lead.PhoneMaxLength).Matches(@"^[0-9+()\-\s]*$").When(x => !string.IsNullOrWhiteSpace(x.Phone))
            .WithMessage("Phone may contain digits, spaces and + ( ) - only.");
        RuleFor(x => x.Source).IsInEnum();
        RuleFor(x => x.Status).IsInEnum().Must(s => s is LeadStatus.New or LeadStatus.Contacted or LeadStatus.Qualified)
            .WithMessage("Use the convert or lost actions to close a lead.");
        RuleFor(x => x.EstimatedValue).InclusiveBetween(0, 1_000_000_000).When(x => x.EstimatedValue.HasValue);
        RuleFor(x => x.Notes).MaximumLength(Lead.NotesMaxLength);
    }
}

internal sealed class OpportunityRequestValidator : AbstractValidator<OpportunityRequest>
{
    public OpportunityRequestValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(Opportunity.TitleMaxLength);
        RuleFor(x => x.Amount).InclusiveBetween(0, 1_000_000_000);
        RuleFor(x => x.Currency).Matches("^[A-Za-z]{3}$").When(x => !string.IsNullOrWhiteSpace(x.Currency)).WithMessage("Use a 3-letter currency code (TRY, USD, EUR).");
        RuleFor(x => x.Notes).MaximumLength(Opportunity.NotesMaxLength);
        RuleFor(x => x.Probability).InclusiveBetween(0, 100).When(x => x.Probability.HasValue);
    }
}

internal sealed class ActivityRequestValidator : AbstractValidator<ActivityRequest>
{
    public ActivityRequestValidator()
    {
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Subject).NotEmpty().MaximumLength(Activity.SubjectMaxLength);
        RuleFor(x => x.Body).MaximumLength(Activity.BodyMaxLength);
        RuleFor(x => x).Must(x => x.LeadId.HasValue || x.OpportunityId.HasValue || x.ClientId.HasValue)
            .WithName("Link").WithMessage("Link the activity to a lead, an opportunity or a client.");
    }
}

internal sealed class ContactRequestValidator : AbstractValidator<ContactRequest>
{
    public ContactRequestValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(Contact.NameMaxLength);
        RuleFor(x => x.Title).MaximumLength(Contact.TitleMaxLength);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(Lead.EmailMaxLength).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).MaximumLength(Lead.PhoneMaxLength).Matches(@"^[0-9+()\-\s]*$").When(x => !string.IsNullOrWhiteSpace(x.Phone));
        RuleFor(x => x.Notes).MaximumLength(Contact.NotesMaxLength);
    }
}

internal sealed class ReasonRequestValidator : AbstractValidator<ReasonRequest>
{
    public ReasonRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(Lead.ReasonMaxLength);
    }
}
