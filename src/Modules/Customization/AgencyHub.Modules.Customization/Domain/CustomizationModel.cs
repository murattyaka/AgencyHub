using AgencyHub.SharedKernel.Domain;
using AgencyHub.SharedKernel.Tenancy;

namespace AgencyHub.Modules.Customization.Domain;

/// <summary>
/// An agency-defined field on clients, projects or tasks (ADR-046). The key is generated once from the first label
/// and never changes, so renaming a field keeps its values and the workflows that use it.
/// </summary>
internal sealed class CustomFieldDefinition : Entity, ITenantOwned, IAuditableEntity
{
    public const int EntityTypeMaxLength = 20;
    public const int KeyMaxLength = 30;
    public const int LabelMaxLength = 60;
    public const int TypeMaxLength = 20;
    public const int OptionsMaxLength = 2000;

    private CustomFieldDefinition()
    {
    }

    public CustomFieldDefinition(string entityType, string key, string type)
    {
        EntityType = entityType;
        Key = key;
        Type = type;
    }

    public Guid AgencyId { get; private set; }

    public string EntityType { get; private set; } = string.Empty;

    public string Key { get; private set; } = string.Empty;

    public string Label { get; private set; } = string.Empty;

    /// <summary>Fixed after creation (changing the type would invalidate stored values).</summary>
    public string Type { get; private set; } = string.Empty;

    /// <summary>Choice fields: JSON array of option texts.</summary>
    public string OptionsJson { get; private set; } = "[]";

    public bool IsRequired { get; private set; }

    public int SortOrder { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(string label, string optionsJson, bool isRequired, int sortOrder)
    {
        Label = label.Trim();
        OptionsJson = optionsJson;
        IsRequired = isRequired;
        SortOrder = sortOrder;
    }
}

/// <summary>All custom field values of one record, as a JSON object (key → text).</summary>
internal sealed class CustomFieldValueSet : Entity, ITenantOwned
{
    public const int ValuesMaxLength = 64_000;

    private CustomFieldValueSet()
    {
    }

    public CustomFieldValueSet(string entityType, Guid entityId)
    {
        EntityType = entityType;
        EntityId = entityId;
    }

    public Guid AgencyId { get; private set; }

    public string EntityType { get; private set; } = string.Empty;

    public Guid EntityId { get; private set; }

    public string ValuesJson { get; private set; } = "{}";

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Set(string valuesJson, DateTimeOffset atUtc, Guid? userId)
    {
        ValuesJson = valuesJson;
        UpdatedAtUtc = atUtc;
        UpdatedBy = userId;
    }
}

/// <summary>
/// A public form (e.g. "Müşteri talep formu"). Anyone with the link can submit while it is published; the random
/// <see cref="PublicToken"/> is the only way to reach it from outside.
/// </summary>
internal sealed class Form : Entity, ITenantOwned, IAuditableEntity
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 1000;
    public const int SuccessMessageMaxLength = 300;
    public const int TokenLength = 32;

    private Form()
    {
    }

    public Form(string publicToken)
    {
        PublicToken = publicToken;
    }

    public Guid AgencyId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public string PublicToken { get; private set; } = string.Empty;

    public bool IsPublished { get; private set; }

    /// <summary>JSON array of form fields (validated by the service).</summary>
    public string FieldsJson { get; private set; } = "[]";

    public string? SuccessMessage { get; private set; }

    public bool CreateLead { get; private set; }

    /// <summary>JSON object mapping lead properties (name, email, phone, company) to form field keys.</summary>
    public string LeadMappingJson { get; private set; } = "{}";

    public int SubmissionCount { get; private set; }

    public DateTimeOffset? LastSubmissionAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public void Update(string name, string? description, string fieldsJson, string? successMessage, bool createLead, string leadMappingJson, bool isPublished)
    {
        Name = name.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        FieldsJson = fieldsJson;
        SuccessMessage = string.IsNullOrWhiteSpace(successMessage) ? null : successMessage.Trim();
        CreateLead = createLead;
        LeadMappingJson = leadMappingJson;
        IsPublished = isPublished;
    }

    public void NewToken(string publicToken) => PublicToken = publicToken;

    public void RecordSubmission(DateTimeOffset atUtc)
    {
        SubmissionCount++;
        LastSubmissionAtUtc = atUtc;
    }
}

/// <summary>One submitted form. The client IP is kept only as a salted hash (abuse checks, KVKK).</summary>
internal sealed class FormSubmission : Entity, ITenantOwned
{
    public const int DataMaxLength = 16_000;
    public const int HashLength = 64;

    private FormSubmission()
    {
    }

    public FormSubmission(Guid formId, string dataJson, DateTimeOffset submittedAtUtc, string? ipHash)
    {
        FormId = formId;
        DataJson = dataJson;
        SubmittedAtUtc = submittedAtUtc;
        IpHash = ipHash;
    }

    public Guid AgencyId { get; private set; }

    public Guid FormId { get; private set; }

    public string DataJson { get; private set; } = "{}";

    public DateTimeOffset SubmittedAtUtc { get; private set; }

    public string? IpHash { get; private set; }

    public Guid? LeadId { get; private set; }

    public void LinkLead(Guid leadId) => LeadId = leadId;
}

/// <summary>A named filter set of a list page; personal, or shared with the agency by an Owner/Admin.</summary>
internal sealed class SavedView : Entity, ITenantOwned
{
    public const int PageMaxLength = 30;
    public const int NameMaxLength = 60;
    public const int StateMaxLength = 2000;

    private SavedView()
    {
    }

    public SavedView(Guid ownerUserId, string page, string name, string stateJson, bool isShared, DateTimeOffset createdAtUtc)
    {
        OwnerUserId = ownerUserId;
        Page = page;
        Name = name.Trim();
        StateJson = stateJson;
        IsShared = isShared;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid AgencyId { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public string Page { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string StateJson { get; private set; } = "{}";

    public bool IsShared { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }
}
