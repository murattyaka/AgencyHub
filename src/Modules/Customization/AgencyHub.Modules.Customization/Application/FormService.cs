using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgencyHub.Infrastructure.Files;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Crm.Contracts;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.Modules.Customization.Domain;
using AgencyHub.Modules.Customization.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Tenancy;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Customization.Application;

internal sealed class CustomizationOptions
{
    public const string SectionName = "Customization";

    /// <summary>Accepted submissions per form per hour; more answer 429 (spam storms).</summary>
    public int MaxSubmissionsPerFormPerHour { get; set; } = 60;

    /// <summary>Submissions older than this are deleted (KVKK).</summary>
    public int SubmissionRetentionDays { get; set; } = 365;
}

/// <param name="Key">Letters and digits, starts with a lowercase letter; empty = generated from the label.</param>
/// <param name="Label">Question shown to the visitor.</param>
/// <param name="Type">Text, LongText, Email, Phone, Number, Date, Choice, Checkbox.</param>
/// <param name="Required">Must be answered.</param>
/// <param name="Options">Choice: the options.</param>
/// <param name="Placeholder">Hint text.</param>
internal sealed record FormFieldDefinition(string Key, string Label, string Type, bool Required, IReadOnlyList<string>? Options, string? Placeholder);

/// <summary>Which form fields fill the CRM lead (keys of the form's fields).</summary>
internal sealed record LeadMapping(string? NameField, string? EmailField, string? PhoneField, string? CompanyField);

internal sealed record FormRequest(
    string Name,
    string? Description,
    IReadOnlyList<FormFieldDefinition>? Fields,
    string? SuccessMessage,
    bool CreateLead,
    LeadMapping? LeadMapping,
    bool IsPublished);

internal sealed record FormResponse(
    Guid Id,
    string Name,
    string? Description,
    IReadOnlyList<FormFieldDefinition> Fields,
    string? SuccessMessage,
    bool CreateLead,
    LeadMapping LeadMapping,
    bool IsPublished,
    string PublicToken,
    int SubmissionCount,
    DateTimeOffset? LastSubmissionAtUtc,
    DateTimeOffset CreatedAtUtc);

internal sealed record SubmissionQuery(int? Page, int? PageSize);

/// <param name="Label">Question.</param>
/// <param name="Value">Answer as shown (for a file: its name).</param>
/// <param name="FileId">Set for file answers: the admin can download the file with this id.</param>
internal sealed record AnswerItem(string Label, string Value, Guid? FileId = null);

internal sealed record SubmissionResponse(Guid Id, DateTimeOffset SubmittedAtUtc, IReadOnlyList<AnswerItem> Answers, Guid? LeadId);

internal sealed record PublicFormField(string Key, string Label, string Type, bool Required, IReadOnlyList<string> Options, string? Placeholder);

/// <param name="Name">Form title.</param>
/// <param name="Description">Intro text.</param>
/// <param name="Fields">Questions.</param>
/// <param name="CaptchaSiteKey">Set when visitors must solve a reCAPTCHA before sending (public key, safe to show).</param>
/// <param name="HasLogo">The agency uploaded a logo; the page may show it from the public logo address.</param>
internal sealed record PublicFormResponse(string Name, string? Description, IReadOnlyList<PublicFormField> Fields, string? CaptchaSiteKey = null, bool HasLogo = false);

internal sealed record PublicUploadResponse(Guid FileId, string Name);

internal enum PublicUploadStatus
{
    Accepted = 1,
    NotFound = 2,
    TooMany = 3,
    Invalid = 4,

    /// <summary>The antivirus found a signature in the file.</summary>
    Infected = 5,

    /// <summary>The antivirus is configured but could not be reached: the file is not stored.</summary>
    ScannerUnavailable = 6,
}

/// <param name="Values">Answers by field key (strings, numbers or booleans).</param>
/// <param name="Hp">Honeypot: hidden from people; bots that fill it are silently ignored.</param>
/// <param name="CaptchaToken">The visitor's reCAPTCHA answer (only when the form asks for it).</param>
internal sealed record PublicSubmitRequest(IReadOnlyDictionary<string, JsonElement>? Values, string? Hp, string? CaptchaToken = null);

internal sealed record PublicSubmitResponse(string Message);

internal enum PublicSubmitStatus
{
    Accepted = 1,
    NotFound = 2,
    TooMany = 3,

    /// <summary>The CAPTCHA was missing or wrong.</summary>
    CaptchaFailed = 4,

    /// <summary>The CAPTCHA service could not be reached.</summary>
    CaptchaUnavailable = 5,
}

internal sealed class FormRequestValidator : AbstractValidator<FormRequest>
{
    public FormRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Form.NameMaxLength);
        RuleFor(x => x.Description).MaximumLength(Form.DescriptionMaxLength);
        RuleFor(x => x.SuccessMessage).MaximumLength(Form.SuccessMessageMaxLength);
    }
}

/// <summary>Form oluşturucu (ADR-046), Owner/Admin: forms, their public link and received submissions.</summary>
internal sealed class FormService
{
    public const int MaxFields = 20;
    public const int LabelMaxLength = 100;

    /// <summary>Keys that would collide with Akış Stüdyosu fields of the "Form gönderildi" trigger.</summary>
    public static readonly IReadOnlySet<string> ReservedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "formId", "formName", "submissionId", "leadId", "workflowName", "runDate", "approvedBy", "approvalComment", "createdTaskTitle", "emailRecipientCount", "createdTaskDue", "crmFollowUpCreated", "hp",
    };

    private readonly CustomizationModuleDbContext _db;
    private readonly IValidator<FormRequest> _validator;
    private readonly IFileStore _files;

    public FormService(CustomizationModuleDbContext db, IValidator<FormRequest> validator, IFileStore files)
    {
        _db = db;
        _validator = validator;
        _files = files;
    }

    public async Task<IReadOnlyList<FormResponse>> ListAsync(CancellationToken ct)
    {
        var forms = await _db.Forms.AsNoTracking().OrderBy(f => f.Name).ThenBy(f => f.Id).ToListAsync(ct);
        return forms.Select(ToResponse).ToList();
    }

    public async Task<FormResponse> GetAsync(Guid id, CancellationToken ct) => ToResponse(await FindAsync(id, tracking: false, ct));

    public async Task<FormResponse> CreateAsync(FormRequest request, CancellationToken ct)
    {
        var (fields, mapping) = await ValidateAsync(request, ct);
        var form = new Form(NewToken());
        form.Update(request.Name, request.Description, CustomizationJson.Serialize(fields), request.SuccessMessage, request.CreateLead, CustomizationJson.Serialize(mapping), request.IsPublished);
        _db.Forms.Add(form);
        await _db.SaveChangesAsync(ct);
        return ToResponse(form);
    }

    public async Task<FormResponse> UpdateAsync(Guid id, FormRequest request, CancellationToken ct)
    {
        var (fields, mapping) = await ValidateAsync(request, ct);
        var form = await FindAsync(id, tracking: true, ct);
        form.Update(request.Name, request.Description, CustomizationJson.Serialize(fields), request.SuccessMessage, request.CreateLead, CustomizationJson.Serialize(mapping), request.IsPublished);
        await _db.SaveChangesAsync(ct);
        return ToResponse(form);
    }

    /// <summary>New public link; the old one stops working at once (e.g. after it leaked to spammers).</summary>
    public async Task<FormResponse> RotateLinkAsync(Guid id, CancellationToken ct)
    {
        var form = await FindAsync(id, tracking: true, ct);
        form.NewToken(NewToken());
        await _db.SaveChangesAsync(ct);
        return ToResponse(form);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var form = await FindAsync(id, tracking: true, ct);
        var files = (await _db.Submissions.AsNoTracking().Where(s => s.FormId == id).Select(s => s.DataJson).ToListAsync(ct)).SelectMany(FileIds).ToList();
        _db.Forms.Remove(form); // submissions cascade
        await _db.SaveChangesAsync(ct);
        foreach (var file in files)
        {
            _files.Delete(form.AgencyId, FileAreas.FormFiles, file); // attachments go with the answers (KVKK)
        }
    }

    public async Task<PagedResult<SubmissionResponse>> SubmissionsAsync(Guid id, SubmissionQuery query, CancellationToken ct)
    {
        var form = await FindAsync(id, tracking: false, ct);
        var fields = CustomizationJson.Deserialize<List<FormFieldDefinition>>(form.FieldsJson);
        var page = await _db.Submissions.AsNoTracking()
            .Where(s => s.FormId == id)
            .OrderByDescending(s => s.SubmittedAtUtc).ThenBy(s => s.Id)
            .ToPagedResultAsync(new PageRequest { Page = query.Page ?? 1, PageSize = query.PageSize ?? PageRequest.DefaultPageSize }, ct);
        return new PagedResult<SubmissionResponse>(page.Items.Select(s => ToSubmission(s, fields)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    internal static SubmissionResponse ToSubmission(FormSubmission s, IReadOnlyList<FormFieldDefinition> fields)
    {
        var data = CustomizationJson.ReadValues(s.DataJson);
        var answers = fields.Where(f => data.TryGetValue(f.Key, out var v) && !string.IsNullOrEmpty(v))
            .Select(f => new AnswerItem(f.Label, FieldRules.Display(f.Type, data[f.Key]),
                f.Type == CustomFieldTypes.File && FieldRules.TryParseFile(data[f.Key], out var fileId, out _) ? fileId : null))
            .ToList();
        return new SubmissionResponse(s.Id, s.SubmittedAtUtc, answers, s.LeadId);
    }

    /// <summary>Ids of the files attached to a stored submission.</summary>
    internal static IEnumerable<Guid> FileIds(string dataJson) =>
        CustomizationJson.ReadValues(dataJson).Values.Select(v => FieldRules.TryParseFile(v, out var id, out _) ? id : Guid.Empty).Where(id => id != Guid.Empty);

    /// <summary>An attachment for the admin; null when the submission or file does not belong to this form (tenant filter applies).</summary>
    public async Task<(Stream Content, StoredFileInfo Info)?> OpenFileAsync(Guid formId, Guid submissionId, Guid fileId, CancellationToken ct)
    {
        var form = await FindAsync(formId, tracking: false, ct);
        var submission = await _db.Submissions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == submissionId && s.FormId == formId, ct);
        if (submission is null || !FileIds(submission.DataJson).Contains(fileId))
        {
            return null;
        }

        return await _files.OpenAsync(form.AgencyId, FileAreas.FormFiles, fileId, ct);
    }

    private async Task<Form> FindAsync(Guid id, bool tracking, CancellationToken ct)
    {
        var query = tracking ? _db.Forms : _db.Forms.AsNoTracking();
        return await query.SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Form", id);
    }

    private async Task<(List<FormFieldDefinition> Fields, LeadMapping Mapping)> ValidateAsync(FormRequest request, CancellationToken ct)
    {
        await _validator.ValidateAndThrowAsync(request, ct);
        var errors = new List<ValidationFailure>();
        var input = request.Fields ?? [];
        if (input.Count == 0 || input.Count > MaxFields)
        {
            errors.Add(new ValidationFailure("fields", $"Forma 1–{MaxFields} alan ekleyin."));
        }

        var fields = new List<FormFieldDefinition>();
        for (var i = 0; i < Math.Min(input.Count, MaxFields); i++)
        {
            var f = input[i];
            var path = $"fields[{i}]";
            var label = f?.Label?.Trim() ?? string.Empty;
            if (f is null || label.Length is 0 or > LabelMaxLength)
            {
                errors.Add(new ValidationFailure($"{path}.label", $"Soru metni 1–{LabelMaxLength} karakter olmalı."));
                continue;
            }

            var key = string.IsNullOrWhiteSpace(f.Key) ? FieldRules.Unique(FieldRules.KeyFromLabel(label), fields.Select(x => x.Key).Concat(ReservedKeys).ToList()) : f.Key.Trim();
            if (!FieldRules.IsValidKey(key))
            {
                errors.Add(new ValidationFailure($"{path}.key", "Alan anahtarı küçük harfle başlamalı; yalnızca İngilizce harf ve rakam içermeli (en fazla 30)."));
            }
            else if (ReservedKeys.Contains(key) || fields.Any(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add(new ValidationFailure($"{path}.key", $"\"{key}\" anahtarı kullanılamaz ya da tekrarlanıyor."));
            }

            if (!FieldRules.FormFieldTypeList.Contains(f.Type))
            {
                errors.Add(new ValidationFailure($"{path}.type", "Geçerli bir alan türü seçin."));
                continue;
            }

            if (FieldRules.NormalizeOptions(f.Type, f.Options, out var options) is { } optionError)
            {
                errors.Add(new ValidationFailure($"{path}.options", optionError));
            }

            var placeholder = string.IsNullOrWhiteSpace(f.Placeholder) ? null : f.Placeholder.Trim();
            if (placeholder?.Length > LabelMaxLength)
            {
                errors.Add(new ValidationFailure($"{path}.placeholder", $"İpucu en fazla {LabelMaxLength} karakter olabilir."));
            }

            fields.Add(new FormFieldDefinition(key, label, f.Type, f.Required, options.Count == 0 ? null : options, placeholder));
        }

        var mapping = request.LeadMapping ?? new LeadMapping(null, null, null, null);
        mapping = new LeadMapping(Blank(mapping.NameField), Blank(mapping.EmailField), Blank(mapping.PhoneField), Blank(mapping.CompanyField));
        if (request.CreateLead)
        {
            CheckMapping(fields, mapping.NameField, "nameField", "Ad", [CustomFieldTypes.Text], required: true, errors);
            CheckMapping(fields, mapping.EmailField, "emailField", "E-posta", [CustomFieldTypes.Email], required: false, errors);
            CheckMapping(fields, mapping.PhoneField, "phoneField", "Telefon", [CustomFieldTypes.Phone], required: false, errors);
            CheckMapping(fields, mapping.CompanyField, "companyField", "Firma", [CustomFieldTypes.Text], required: false, errors);
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        return (fields, mapping);

        static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static void CheckMapping(List<FormFieldDefinition> fields, string? key, string property, string label, string[] types, bool required, List<ValidationFailure> errors)
    {
        if (key is null)
        {
            if (required)
            {
                errors.Add(new ValidationFailure($"leadMapping.{property}", $"CRM adayı için \"{label}\" alanını seçin."));
            }

            return;
        }

        if (!fields.Any(f => f.Key == key && types.Contains(f.Type)))
        {
            errors.Add(new ValidationFailure($"leadMapping.{property}", $"\"{label}\" için formdaki uygun türde bir alanı seçin."));
        }
    }

    internal static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static FormResponse ToResponse(Form f) =>
        new(f.Id, f.Name, f.Description, CustomizationJson.Deserialize<List<FormFieldDefinition>>(f.FieldsJson), f.SuccessMessage, f.CreateLead,
            CustomizationJson.Deserialize<LeadMapping>(f.LeadMappingJson), f.IsPublished, f.PublicToken, f.SubmissionCount, f.LastSubmissionAtUtc, f.CreatedAtUtc);
}

/// <summary>
/// Public (anonymous) side of forms. The random token in the link selects the form across tenants; only then is
/// the tenant set. Answers are validated against the form, only declared fields are stored.
/// </summary>
internal sealed partial class PublicFormService
{
    public const int MaxBodyBytes = 32 * 1024;

    /// <summary>Largest attachment of a form answer.</summary>
    public const int MaxFileBytes = 5 * 1024 * 1024;

    /// <summary>Unsent uploads an agency may hold at once (older than a day are removed on the next upload).</summary>
    public const int MaxPendingFiles = 200;
    public const string DefaultSuccessMessage = "Teşekkürler, başvurunuz alındı.";

    private readonly CustomizationModuleDbContext _db;
    private readonly ITenantContextSetter _tenant;
    private readonly IEnumerable<ICrmLeadWriter> _leads;
    private readonly IEnumerable<IAutomationEventPublisher> _automation;
    private readonly IEnumerable<ISettingsReader> _settings;
    private readonly IOptions<CustomizationOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PublicFormService> _logger;
    private readonly ICaptchaVerifier _captcha;
    private readonly IFileStore _files;
    private readonly IMalwareScanner _scanner;

    public PublicFormService(
        CustomizationModuleDbContext db,
        ITenantContextSetter tenant,
        IEnumerable<ICrmLeadWriter> leads,
        IEnumerable<IAutomationEventPublisher> automation,
        IEnumerable<ISettingsReader> settings,
        IOptions<CustomizationOptions> options,
        TimeProvider timeProvider,
        ILogger<PublicFormService> logger,
        ICaptchaVerifier captcha,
        IFileStore files,
        IMalwareScanner scanner)
    {
        _scanner = scanner;
        _files = files;
        _captcha = captcha;
        _db = db;
        _tenant = tenant;
        _leads = leads;
        _automation = automation;
        _settings = settings;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<PublicFormResponse?> GetAsync(string token, CancellationToken ct)
    {
        var form = await FindPublishedAsync(token, ct);
        if (form is null)
        {
            return null;
        }

        _tenant.SetTenant(form.AgencyId);
        var fields = CustomizationJson.Deserialize<List<FormFieldDefinition>>(form.FieldsJson);
        return new PublicFormResponse(form.Name, form.Description,
            fields.Select(f => new PublicFormField(f.Key, f.Label, f.Type, f.Required, f.Options ?? [], f.Placeholder)).ToList(),
            await CaptchaSiteKeyAsync(ct),
            await _files.InfoAsync(form.AgencyId, FileAreas.Logo, FileAreas.LogoId, ct) is not null);
    }

    /// <summary>The agency logo for the public form page (the form's token selects the agency).</summary>
    public async Task<(Stream Content, StoredFileInfo Info)?> LogoAsync(string token, CancellationToken ct)
    {
        var form = await FindPublishedAsync(token, ct);
        return form is null ? null : await _files.OpenAsync(form.AgencyId, FileAreas.Logo, FileAreas.LogoId, ct);
    }

    /// <summary>
    /// One attachment for a "File" question, before the form is sent. The server decides the type from the content,
    /// keeps the file in the agency's pending area and returns its id; unsent files are removed after a day.
    /// </summary>
    public async Task<(PublicUploadStatus Status, PublicUploadResponse? Result)> UploadAsync(string token, Stream content, string? fileName, CancellationToken ct)
    {
        var form = await FindPublishedAsync(token, ct);
        if (form is null || !CustomizationJson.Deserialize<List<FormFieldDefinition>>(form.FieldsJson).Any(f => f.Type == CustomFieldTypes.File))
        {
            return (PublicUploadStatus.NotFound, null);
        }

        var name = FileSniffer.CleanName(fileName);
        var header = new byte[FileSniffer.HeaderLength];
        var read = 0;
        while (read < header.Length)
        {
            var n = await content.ReadAsync(header.AsMemory(read), ct);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        if (FileSniffer.Detect(header.AsSpan(0, read), name) is not { } kind)
        {
            return (PublicUploadStatus.Invalid, null);
        }

        // Disk cap per agency (spam storms): old unsent files go first.
        _files.DeleteOlderThan(form.AgencyId, FileAreas.Pending, TimeSpan.FromHours(24));
        if (_files.Count(form.AgencyId, FileAreas.Pending) >= MaxPendingFiles)
        {
            return (PublicUploadStatus.TooMany, null);
        }

        using var whole = new MemoryStream();
        await whole.WriteAsync(header.AsMemory(0, read), ct);
        await content.CopyToAsync(whole, ct);
        if (whole.Length > MaxFileBytes)
        {
            return (PublicUploadStatus.Invalid, null);
        }

        if (_scanner.IsEnabled)
        {
            whole.Position = 0;
            var scan = await _scanner.ScanAsync(whole, ct);
            if (scan.Outcome != ScanOutcome.Clean)
            {
                return (scan.Outcome == ScanOutcome.Infected ? PublicUploadStatus.Infected : PublicUploadStatus.ScannerUnavailable, null);
            }
        }

        whole.Position = 0;
        var id = Guid.NewGuid();
        await _files.SaveAsync(form.AgencyId, FileAreas.Pending, id, whole, new StoredFileInfo(name, FileSniffer.ContentType(kind), whole.Length), ct);
        return (PublicUploadStatus.Accepted, new PublicUploadResponse(id, name));
    }

    /// <summary>Swaps each uploaded file id for "id|name" and moves the file from pending to the form's files.</summary>
    private async Task AttachFilesAsync(Guid agencyId, IReadOnlyList<FormFieldDefinition> fields, Dictionary<string, string?> values, CancellationToken ct)
    {
        var errors = new List<ValidationFailure>();
        foreach (var field in fields.Where(f => f.Type == CustomFieldTypes.File && values.ContainsKey(f.Key)))
        {
            var id = Guid.ParseExact(values[field.Key]!, "N");
            var info = await _files.InfoAsync(agencyId, FileAreas.Pending, id, ct);
            if (info is null)
            {
                errors.Add(new ValidationFailure($"values.{field.Key}", $"\"{field.Label}\" için dosya bulunamadı; yeniden yükleyin."));
                continue;
            }

            _files.Move(agencyId, FileAreas.Pending, FileAreas.FormFiles, id);
            values[field.Key] = $"{id:N}|{info.Name}";
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
    }

    /// <summary>The site key when this agency's forms ask for a CAPTCHA (keys configured and not switched off). Tenant must be set.</summary>
    private async Task<string?> CaptchaSiteKeyAsync(CancellationToken ct)
    {
        if (!_captcha.IsConfigured)
        {
            return null;
        }

        var settings = _settings.FirstOrDefault() is { } reader ? await reader.GetAsync(ct) : EffectiveSettings.Empty;
        return settings.Text(SettingKeys.FormCaptcha) == "off" ? null : _captcha.SiteKey;
    }

    public async Task<(PublicSubmitStatus Status, string? Message)> SubmitAsync(string token, PublicSubmitRequest request, string? clientIp, CancellationToken ct)
    {
        var found = await FindPublishedAsync(token, ct);
        if (found is null)
        {
            return (PublicSubmitStatus.NotFound, null);
        }

        var message = found.SuccessMessage ?? DefaultSuccessMessage;
        if (!string.IsNullOrEmpty(request.Hp))
        {
            return (PublicSubmitStatus.Accepted, message); // honeypot: look successful, store nothing
        }

        var fields = CustomizationJson.Deserialize<List<FormFieldDefinition>>(found.FieldsJson);
        var values = Validate(fields, request.Values);

        _tenant.SetTenant(found.AgencyId);
        if (await CaptchaSiteKeyAsync(ct) is not null)
        {
            switch (await _captcha.VerifyAsync(request.CaptchaToken, clientIp, ct))
            {
                case CaptchaResult.Failed:
                    return (PublicSubmitStatus.CaptchaFailed, null);
                case CaptchaResult.Unavailable:
                    return (PublicSubmitStatus.CaptchaUnavailable, null);
            }
        }

        var limits = _settings.FirstOrDefault() is { } reader ? await reader.GetAsync(ct) : EffectiveSettings.Empty; // agency parameters (ADR-048)
        var now = _timeProvider.GetUtcNow();
        var hourAgo = now.AddHours(-1);
        var formId = found.Id;
        if (await _db.Submissions.CountAsync(s => s.FormId == formId && s.SubmittedAtUtc >= hourAgo, ct) >= Math.Max(1, limits.GetInt(SettingKeys.FormMaxSubmissionsPerHour, _options.Value.MaxSubmissionsPerFormPerHour)))
        {
            return (PublicSubmitStatus.TooMany, null);
        }

        await AttachFilesAsync(found.AgencyId, fields, values, ct);
        var form = await _db.Forms.SingleAsync(f => f.Id == formId, ct);
        var submission = new FormSubmission(form.Id, CustomizationJson.Serialize(values), now, HashIp(clientIp, form.Id));
        _db.Submissions.Add(submission);
        form.RecordSubmission(now);
        await _db.SaveChangesAsync(ct);

        await CreateLeadAsync(form, fields, values, submission, ct);
        await PublishAsync(form, values, submission, ct);
        await CleanupAsync(form.AgencyId, form.Id, now, limits.GetInt(SettingKeys.FormSubmissionRetentionDays, _options.Value.SubmissionRetentionDays), ct);
        return (PublicSubmitStatus.Accepted, message);
    }

    internal static Dictionary<string, string?> Validate(IReadOnlyList<FormFieldDefinition> fields, IReadOnlyDictionary<string, JsonElement>? input)
    {
        var errors = new List<ValidationFailure>();
        var values = new Dictionary<string, string?>();
        foreach (var field in fields)
        {
            string? raw = null;
            if (input is not null && input.TryGetValue(field.Key, out var element))
            {
                raw = element.ValueKind switch
                {
                    JsonValueKind.String => element.GetString(),
                    JsonValueKind.Number => element.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => null,
                };
            }

            var error = FieldRules.Normalize(field.Label, field.Type, field.Required, field.Options ?? [], raw, out var value);
            if (error is not null)
            {
                errors.Add(new ValidationFailure($"values.{field.Key}", error));
            }
            else if (value is not null)
            {
                values[field.Key] = value;
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        return values;
    }

    private async Task<Form?> FindPublishedAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || token.Length != Form.TokenLength || !TokenPattern().IsMatch(token))
        {
            return null;
        }

        // SECURITY REVIEWED: the unguessable link token selects the form across tenants (capability URL);
        // nothing else of the agency is read before the tenant is set from the form itself.
        return await _db.Forms.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName]).AsNoTracking()
            .SingleOrDefaultAsync(f => f.PublicToken == token && f.IsPublished, ct);
    }

    private async Task CreateLeadAsync(Form form, List<FormFieldDefinition> fields, Dictionary<string, string?> values, FormSubmission submission, CancellationToken ct)
    {
        if (!form.CreateLead || _leads.FirstOrDefault() is not { } writer)
        {
            return;
        }

        var mapping = CustomizationJson.Deserialize<LeadMapping>(form.LeadMappingJson);
        string? Get(string? key) => key is null ? null : values.GetValueOrDefault(key);
        var name = Get(mapping.NameField);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var notes = new StringBuilder().Append(CultureInfo.InvariantCulture, $"\"{form.Name}\" formundan:");
        foreach (var f in fields.Where(f => values.ContainsKey(f.Key)))
        {
            notes.Append('\n').Append(f.Label).Append(": ").Append(FieldRules.Display(f.Type, values[f.Key]));
        }

        try
        {
            var leadId = await writer.CreateLeadAsync(new CrmLeadInput(name, Get(mapping.CompanyField), Get(mapping.EmailField), Get(mapping.PhoneField), notes.ToString()), ct);
            submission.LinkLead(leadId);
            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is ValidationException or BusinessRuleException)
        {
            LogLeadFailed(_logger, ex, form.Id); // the submission is kept; the admin sees it under the form
        }
    }

    private async Task PublishAsync(Form form, Dictionary<string, string?> values, FormSubmission submission, CancellationToken ct)
    {
        // Workflows see the file's name, not the internal "id|name" value.
        var data = values.ToDictionary(v => v.Key, v => FieldRules.TryParseFile(v.Value, out _, out var fileName) ? fileName : v.Value);
        data["formId"] = form.Id.ToString();
        data["formName"] = form.Name;
        data["submissionId"] = submission.Id.ToString();
        data["leadId"] = submission.LeadId?.ToString();
        foreach (var publisher in _automation)
        {
            await publisher.PublishAsync(new AutomationEvent(AutomationEventTypes.FormSubmitted, $"form:{submission.Id:N}", data), ct);
        }
    }

    private async Task CleanupAsync(Guid agencyId, Guid formId, DateTimeOffset now, int retentionDays, CancellationToken ct)
    {
        var before = now.AddDays(-Math.Max(1, retentionDays));
        var expired = _db.Submissions.Where(s => s.FormId == formId && s.SubmittedAtUtc < before);
        var files = (await expired.Select(s => s.DataJson).ToListAsync(ct)).SelectMany(FormService.FileIds).ToList();
        await expired.ExecuteDeleteAsync(ct);
        foreach (var file in files)
        {
            _files.Delete(agencyId, FileAreas.FormFiles, file); // attachments are kept no longer than the answers (KVKK)
        }
    }

    /// <summary>Salted SHA-256 of the client address: lets an admin see repeated senders without storing the IP.</summary>
    internal static string? HashIp(string? ip, Guid formId) =>
        string.IsNullOrEmpty(ip) ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{formId:N}:{ip}")));

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex TokenPattern();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Form {FormId}: the CRM lead could not be created from a submission")]
    private static partial void LogLeadFailed(ILogger logger, Exception exception, Guid formId);
}

/// <summary>Contract adapter for Akış Stüdyosu.</summary>
internal sealed class FormDirectory : IFormDirectory
{
    private readonly CustomizationModuleDbContext _db;

    public FormDirectory(CustomizationModuleDbContext db) => _db = db;

    public async Task<IReadOnlyList<FormInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var forms = await _db.Forms.AsNoTracking().OrderBy(f => f.Name).Select(f => new { f.Id, f.Name, f.FieldsJson }).ToListAsync(cancellationToken);
        return forms.Select(f => new FormInfo(f.Id, f.Name,
            CustomizationJson.Deserialize<List<FormFieldDefinition>>(f.FieldsJson).Select(x => new CustomFieldInfo(x.Key, x.Label, x.Type, x.Options ?? [])).ToList())).ToList();
    }
}
