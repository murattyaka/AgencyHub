using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Customization.Domain;
using AgencyHub.Modules.Customization.Infrastructure;
using AgencyHub.Modules.Project.Contracts;
using AgencyHub.Modules.Work.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Security;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Customization.Application;

/// <param name="EntityType">Client, Project or Task (fixed after creation).</param>
/// <param name="Label">Shown label (1–60).</param>
/// <param name="Type">Text, LongText, Number, Date, Choice, Checkbox (fixed after creation).</param>
/// <param name="Options">Choice fields: 1–30 options.</param>
/// <param name="IsRequired">Must be filled when the values are saved.</param>
/// <param name="SortOrder">Display order.</param>
internal sealed record FieldDefinitionRequest(string EntityType, string Label, string Type, IReadOnlyList<string>? Options, bool IsRequired, int? SortOrder);

internal sealed record FieldDefinitionResponse(Guid Id, string EntityType, string Key, string Label, string Type, IReadOnlyList<string> Options, bool IsRequired, int SortOrder);

internal sealed record FieldListQuery(string? EntityType);

internal sealed record ValuesRequest(IReadOnlyDictionary<string, string?>? Values);

internal sealed record ValuesResponse(string EntityType, Guid EntityId, IReadOnlyList<FieldDefinitionResponse> Fields, IReadOnlyDictionary<string, string?> Values, DateTimeOffset? UpdatedAtUtc);

/// <summary>Özel alanlar (ADR-046): definitions are managed by Owner/Admin; values by anyone who may edit the record.</summary>
internal sealed class CustomFieldService
{
    public const int MaxFieldsPerEntity = 30;

    private readonly CustomizationModuleDbContext _db;
    private readonly IClientDirectory _clients;
    private readonly IProjectDirectory _projects;
    private readonly IEnumerable<IWorkItemDirectory> _tasks;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public CustomFieldService(
        CustomizationModuleDbContext db,
        IClientDirectory clients,
        IProjectDirectory projects,
        IEnumerable<IWorkItemDirectory> tasks,
        ICurrentUser currentUser,
        TimeProvider timeProvider)
    {
        _db = db;
        _clients = clients;
        _projects = projects;
        _tasks = tasks;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<FieldDefinitionResponse>> ListAsync(FieldListQuery query, CancellationToken ct)
    {
        var fields = _db.Fields.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.EntityType))
        {
            var type = EntityTypeOrThrow(query.EntityType);
            fields = fields.Where(f => f.EntityType == type);
        }

        var rows = await fields.OrderBy(f => f.EntityType).ThenBy(f => f.SortOrder).ThenBy(f => f.Label).ToListAsync(ct);
        return rows.Select(ToResponse).ToList();
    }

    public async Task<FieldDefinitionResponse> CreateAsync(FieldDefinitionRequest request, CancellationToken ct)
    {
        var entityType = EntityTypeOrThrow(request.EntityType);
        if (!FieldRules.CustomFieldTypeList.Contains(request.Type))
        {
            throw Invalid("type", "Geçerli bir alan türü seçin.");
        }

        var existing = await _db.Fields.Where(f => f.EntityType == entityType).Select(f => new { f.Key, f.SortOrder }).ToListAsync(ct);
        if (existing.Count >= MaxFieldsPerEntity)
        {
            throw new BusinessRuleException($"Bir kayıt türüne en fazla {MaxFieldsPerEntity} özel alan eklenebilir.");
        }

        var (label, options) = ValidateCommon(request);
        var key = FieldRules.Unique(FieldRules.KeyFromLabel(label), existing.Select(e => e.Key).ToList());
        var field = new CustomFieldDefinition(entityType, key, request.Type);
        field.Update(label, CustomizationJson.Serialize(options), request.IsRequired, request.SortOrder ?? (existing.Count == 0 ? 0 : existing.Max(e => e.SortOrder) + 1));
        _db.Fields.Add(field);
        await _db.SaveChangesAsync(ct);
        return ToResponse(field);
    }

    /// <summary>Label, options, required and order can change; the key, record type and value type cannot.</summary>
    public async Task<FieldDefinitionResponse> UpdateAsync(Guid id, FieldDefinitionRequest request, CancellationToken ct)
    {
        var field = await _db.Fields.SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("CustomField", id);
        var (label, options) = ValidateCommon(request with { Type = field.Type });
        field.Update(label, CustomizationJson.Serialize(options), request.IsRequired, request.SortOrder ?? field.SortOrder);
        await _db.SaveChangesAsync(ct);
        return ToResponse(field);
    }

    /// <summary>Removes the field; stored values of it are dropped the next time each record is saved.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var field = await _db.Fields.SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("CustomField", id);
        _db.Fields.Remove(field);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<ValuesResponse> GetValuesAsync(string entityType, Guid entityId, CancellationToken ct)
    {
        var type = EntityTypeOrThrow(entityType);
        await EnsureRecordAsync(type, entityId, ct);
        var fields = await DefinitionsAsync(type, ct);
        var set = await _db.Values.AsNoTracking().SingleOrDefaultAsync(v => v.EntityType == type && v.EntityId == entityId, ct);
        return ToValues(type, entityId, fields, set);
    }

    public const int MaxColumnIds = 100;

    /// <summary>One field of up to <see cref="MaxColumnIds"/> records (list columns). Unknown or foreign ids simply have no entry.</summary>
    public async Task<IReadOnlyDictionary<Guid, string?>> ColumnAsync(string entityType, string key, string ids, CancellationToken ct)
    {
        var type = EntityTypeOrThrow(entityType);
        var wanted = new List<Guid>();
        foreach (var part in (ids ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Guid.TryParse(part, out var id) && !wanted.Contains(id))
            {
                wanted.Add(id);
            }
        }

        if (wanted.Count == 0 || wanted.Count > MaxColumnIds)
        {
            throw Invalid("ids", $"1-{MaxColumnIds} kayıt kimliği verin.");
        }

        var rows = await _db.Values.AsNoTracking()
            .Where(v => v.EntityType == type && wanted.Contains(v.EntityId))
            .Select(v => new { v.EntityId, v.ValuesJson })
            .ToListAsync(ct);
        var result = new Dictionary<Guid, string?>();
        foreach (var row in rows)
        {
            if (CustomizationJson.ReadValues(row.ValuesJson).TryGetValue(key, out var value) && value is not null)
            {
                result[row.EntityId] = value;
            }
        }

        return result;
    }

    public async Task<ValuesResponse> SetValuesAsync(string entityType, Guid entityId, ValuesRequest request, CancellationToken ct)
    {
        var type = EntityTypeOrThrow(entityType);
        await EnsureRecordAsync(type, entityId, ct);
        var fields = await DefinitionsAsync(type, ct);
        var input = request.Values ?? new Dictionary<string, string?>();

        var errors = new List<ValidationFailure>();
        var values = new Dictionary<string, string?>();
        foreach (var field in fields)
        {
            var options = CustomizationJson.Deserialize<List<string>>(field.OptionsJson);
            var error = FieldRules.Normalize(field.Label, field.Type, field.IsRequired, options, input.GetValueOrDefault(field.Key), out var value);
            if (error is not null)
            {
                errors.Add(new ValidationFailure($"values.{field.Key}", error));
            }
            else if (value is not null)
            {
                values[field.Key] = value; // unknown keys and removed fields are dropped
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var set = await _db.Values.SingleOrDefaultAsync(v => v.EntityType == type && v.EntityId == entityId, ct);
        if (set is null)
        {
            set = new CustomFieldValueSet(type, entityId);
            _db.Values.Add(set);
        }

        set.Set(CustomizationJson.Serialize(values), _timeProvider.GetUtcNow(), _currentUser.UserId);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            throw new ConflictException("The values were saved by someone else at the same time; reload and try again.");
        }

        return ToValues(type, entityId, fields, set);
    }

    internal static string EntityTypeOrThrow(string? entityType) =>
        CustomEntityTypes.All.FirstOrDefault(t => string.Equals(t, entityType, StringComparison.OrdinalIgnoreCase))
        ?? throw Invalid("entityType", "Kayıt türü Client, Project ya da Task olmalı.");

    private async Task<List<CustomFieldDefinition>> DefinitionsAsync(string type, CancellationToken ct) =>
        await _db.Fields.AsNoTracking().Where(f => f.EntityType == type).OrderBy(f => f.SortOrder).ThenBy(f => f.Label).ToListAsync(ct);

    /// <summary>The record must exist in the current agency (tenant isolation of values).</summary>
    private async Task EnsureRecordAsync(string type, Guid entityId, CancellationToken ct)
    {
        var exists = type switch
        {
            CustomEntityTypes.Client => await _clients.ExistsAsync(entityId, ct),
            CustomEntityTypes.Project => await _projects.ExistsAsync(entityId, ct),
            _ => _tasks.FirstOrDefault() is { } tasks && await tasks.ExistsAsync(entityId, ct),
        };
        if (!exists)
        {
            throw new NotFoundException(type, entityId);
        }
    }

    private static (string Label, List<string> Options) ValidateCommon(FieldDefinitionRequest request)
    {
        var label = request.Label?.Trim() ?? string.Empty;
        if (label.Length is 0 or > CustomFieldDefinition.LabelMaxLength)
        {
            throw Invalid("label", $"Alan adı 1–{CustomFieldDefinition.LabelMaxLength} karakter olmalı.");
        }

        if (FieldRules.NormalizeOptions(request.Type, request.Options, out var options) is { } error)
        {
            throw Invalid("options", error);
        }

        if (request.SortOrder is < 0 or > 1000)
        {
            throw Invalid("sortOrder", "Sıra 0–1000 arasında olmalı.");
        }

        return (label, options);
    }

    private static ValidationException Invalid(string property, string message) => new([new ValidationFailure(property, message)]);

    internal static FieldDefinitionResponse ToResponse(CustomFieldDefinition f) =>
        new(f.Id, f.EntityType, f.Key, f.Label, f.Type, CustomizationJson.Deserialize<List<string>>(f.OptionsJson), f.IsRequired, f.SortOrder);

    private static ValuesResponse ToValues(string type, Guid entityId, List<CustomFieldDefinition> fields, CustomFieldValueSet? set)
    {
        var stored = set is null ? new Dictionary<string, string?>() : CustomizationJson.ReadValues(set.ValuesJson);
        var values = fields.Where(f => stored.ContainsKey(f.Key)).ToDictionary(f => f.Key, f => stored[f.Key]);
        return new ValuesResponse(type, entityId, fields.Select(ToResponse).ToList(), values, set?.UpdatedAtUtc);
    }
}

/// <summary>Contract adapter for Akış Stüdyosu (current tenant).</summary>
internal sealed class CustomFieldReader : ICustomFieldReader
{
    private readonly CustomizationModuleDbContext _db;

    public CustomFieldReader(CustomizationModuleDbContext db) => _db = db;

    public async Task<IReadOnlyList<CustomFieldInfo>> DefinitionsAsync(string entityType, CancellationToken cancellationToken)
    {
        var rows = await _db.Fields.AsNoTracking().Where(f => f.EntityType == entityType).OrderBy(f => f.SortOrder).ThenBy(f => f.Label).ToListAsync(cancellationToken);
        return rows.Select(f => new CustomFieldInfo(f.Key, f.Label, f.Type, CustomizationJson.Deserialize<List<string>>(f.OptionsJson))).ToList();
    }

    public async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(string entityType, Guid entityId, CancellationToken cancellationToken)
    {
        var json = await _db.Values.AsNoTracking().Where(v => v.EntityType == entityType && v.EntityId == entityId).Select(v => v.ValuesJson).SingleOrDefaultAsync(cancellationToken);
        return json is null ? new Dictionary<string, string?>() : CustomizationJson.ReadValues(json);
    }
}

/// <summary>Deletes the custom values of a record that no longer exists.</summary>
internal sealed class CustomValueCleaner : ICustomValueCleaner
{
    private readonly CustomizationModuleDbContext _db;

    public CustomValueCleaner(CustomizationModuleDbContext db) => _db = db;

    public async Task RemoveAsync(string entityType, Guid entityId, CancellationToken cancellationToken) =>
        await _db.Values.Where(v => v.EntityType == entityType && v.EntityId == entityId).ExecuteDeleteAsync(cancellationToken);
}

/// <summary>Filters records by one custom field; values are JSON per record, so matching happens in memory (agency-sized data).</summary>
internal sealed class CustomFieldFinder : ICustomFieldFinder
{
    private const int MaxScanned = 20000;

    private readonly CustomizationModuleDbContext _db;

    public CustomFieldFinder(CustomizationModuleDbContext db) => _db = db;

    public async Task<IReadOnlyList<Guid>> FindAsync(string entityType, string key, string value, CancellationToken cancellationToken)
    {
        var field = await _db.Fields.AsNoTracking().Where(f => f.EntityType == entityType && f.Key == key).Select(f => f.Type).SingleOrDefaultAsync(cancellationToken);
        if (field is null || string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var wanted = value.Trim();
        var rows = await _db.Values.AsNoTracking()
            .Where(v => v.EntityType == entityType && v.ValuesJson.Contains(key))
            .Take(MaxScanned)
            .Select(v => new { v.EntityId, v.ValuesJson })
            .ToListAsync(cancellationToken);

        var contains = field is CustomFieldTypes.Text or CustomFieldTypes.LongText;
        var ids = new List<Guid>();
        foreach (var row in rows)
        {
            if (!CustomizationJson.ReadValues(row.ValuesJson).TryGetValue(key, out var stored) || stored is null)
            {
                continue;
            }

            var hit = contains
                ? stored.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                : string.Equals(stored, wanted, StringComparison.OrdinalIgnoreCase);
            if (hit)
            {
                ids.Add(row.EntityId);
                if (ids.Count >= ICustomFieldFinder.MaxMatches)
                {
                    break;
                }
            }
        }

        return ids;
    }
}
