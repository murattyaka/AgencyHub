using System.Globalization;
using AgencyHub.Infrastructure.Files;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.Modules.Settings.Domain;
using AgencyHub.Modules.Settings.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Security;
using AgencyHub.SharedKernel.Tenancy;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Settings.Application;

internal sealed class PlatformOptions
{
    public const string SectionName = "Platform";

    /// <summary>E-mail addresses of platform administrators (operator configuration, not editable in the app).</summary>
    public string[] AdminEmails { get; set; } = [];
}

/// <summary>One setting after the platform's bounds and defaults were applied.</summary>
internal sealed record ResolvedSetting(
    SettingDefinition Definition,
    int? Min,
    int? Max,
    string Default,
    string? AgencyValue,
    string Value,
    bool Explicit);

/// <summary>Combines code defaults, platform overrides and an agency's own values (one place, used by API and readers).</summary>
internal sealed class SettingsResolver
{
    private readonly SettingsModuleDbContext _db;

    public SettingsResolver(SettingsModuleDbContext db) => _db = db;

    public async Task<IReadOnlyList<ResolvedSetting>> ResolveAsync(bool includeAgency, CancellationToken ct)
    {
        var overrides = await _db.PlatformOverrides.AsNoTracking().ToDictionaryAsync(o => o.Key, ct);
        var values = includeAgency
            ? await _db.Values.AsNoTracking().ToDictionaryAsync(v => v.Key, v => v.Value, ct)
            : new Dictionary<string, string>();
        return SettingsCatalog.All.Select(d => Resolve(d, overrides.GetValueOrDefault(d.Key), values.GetValueOrDefault(d.Key))).ToList();
    }

    internal static ResolvedSetting Resolve(SettingDefinition d, PlatformSettingOverride? platform, string? agencyRaw)
    {
        int? min = null;
        int? max = null;
        if (d.Type == SettingType.Int)
        {
            min = Math.Max(d.Min ?? int.MinValue, platform?.MinValue ?? int.MinValue);
            max = Math.Min(d.Max ?? int.MaxValue, platform?.MaxValue ?? int.MaxValue);
            if (min > max)
            {
                min = max; // defensive: validation prevents crossing bounds
            }
        }

        var platformDefault = platform?.DefaultValue is { } raw && Check(d, raw, min, max, out var parsed) ? parsed : null;
        var defaultValue = platformDefault ?? d.Default;

        string? agencyValue = null;
        if (d.Scope == SettingScope.Agency && agencyRaw is not null && Check(d, agencyRaw, min, max, out var own))
        {
            agencyValue = own;
        }
        else if (d.Scope == SettingScope.Agency && agencyRaw is not null && d.Type == SettingType.Int && int.TryParse(agencyRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stored))
        {
            // The platform tightened its bounds after the agency saved: the stored value is clamped, never rejected.
            agencyValue = Math.Clamp(stored, min!.Value, max!.Value).ToString(CultureInfo.InvariantCulture);
        }

        var effective = agencyValue ?? defaultValue;
        return new ResolvedSetting(d, min, max, defaultValue, agencyValue, effective, agencyValue is not null || platformDefault is not null);
    }

    private static bool Check(SettingDefinition d, string raw, int? min, int? max, out string? value)
    {
        var error = SettingsCatalog.Normalize(d, raw, min ?? int.MinValue, max ?? int.MaxValue, out value);
        return error is null && value is not null;
    }
}

internal sealed class SettingsReader : ISettingsReader
{
    private readonly SettingsResolver _resolver;

    public SettingsReader(SettingsResolver resolver) => _resolver = resolver;

    public async Task<EffectiveSettings> GetAsync(CancellationToken cancellationToken)
    {
        var resolved = await _resolver.ResolveAsync(includeAgency: true, cancellationToken);
        return new EffectiveSettings(resolved.Where(r => r.Explicit).ToDictionary(r => r.Definition.Key, r => r.Value));
    }

    public async Task<EffectiveSettings> GetPlatformAsync(CancellationToken cancellationToken)
    {
        var resolved = await _resolver.ResolveAsync(includeAgency: false, cancellationToken);
        return new EffectiveSettings(resolved.Where(r => r.Explicit && r.Definition.Scope == SettingScope.Platform).ToDictionary(r => r.Definition.Key, r => r.Value));
    }
}

internal sealed record SettingItem(
    string Key,
    string Group,
    string Label,
    string Description,
    SettingType Type,
    string? Unit,
    IReadOnlyList<SettingOption>? Options,
    int? Min,
    int? Max,
    string Default,
    string Value,
    bool IsCustom);

internal sealed record SettingsResponse(IReadOnlyList<SettingGroup> Groups, IReadOnlyList<SettingItem> Items);

/// <param name="Values">Setting key → new value; null or empty resets the key to its default.</param>
internal sealed record UpdateSettingsRequest(IReadOnlyDictionary<string, string?>? Values);

internal sealed record AppearanceResponse(string? AccentColor, string DefaultTheme, string TimeZone);

internal sealed record WhoAmIResponse(bool IsPlatformAdmin);

internal sealed record PlatformItem(
    string Key,
    string Group,
    string Label,
    string Description,
    SettingType Type,
    SettingScope Scope,
    string? Unit,
    IReadOnlyList<SettingOption>? Options,
    int? CodeMin,
    int? CodeMax,
    string CodeDefault,
    string? DefaultOverride,
    int? MinOverride,
    int? MaxOverride);

internal sealed record PlatformSettingsResponse(IReadOnlyList<SettingGroup> Groups, IReadOnlyList<PlatformItem> Items);

internal sealed record PlatformChange(string Key, string? DefaultValue, int? Min, int? Max);

internal sealed record UpdatePlatformRequest(IReadOnlyList<PlatformChange>? Items);

/// <param name="Key">Setting key.</param>
/// <param name="Label">Turkish name of the setting.</param>
/// <param name="OldValue">The agency's own value before (null = default).</param>
/// <param name="NewValue">The agency's own value after (null = back to the default).</param>
/// <param name="ChangedAtUtc">When.</param>
/// <param name="ChangedBy">Display name of the member (null for system changes).</param>
internal sealed record SettingAuditItem(string Key, string Label, string? OldValue, string? NewValue, DateTimeOffset ChangedAtUtc, string? ChangedBy);

/// <summary>Ayarlar (ADR-048): an agency's Owner/Admin edits its own values; the platform administrator edits defaults and bounds.</summary>
internal sealed class SettingsService
{
    /// <summary>Entries shown in the change history.</summary>
    public const int AuditLimit = 100;

    /// <summary>Largest logo file.</summary>
    public const int MaxLogoBytes = 512 * 1024;

    /// <summary>Audit key of logo changes (the logo is a file, not a parametric setting).</summary>
    public const string LogoKey = "appearance.logo";

    private readonly IFileStore _files;
    private readonly ITenantContext _tenant;
    private readonly SettingsModuleDbContext _db;
    private readonly SettingsResolver _resolver;
    private readonly ICurrentUser _currentUser;
    private readonly IAgencyMemberDirectory _members;
    private readonly IOptions<PlatformOptions> _platform;
    private readonly TimeProvider _timeProvider;

    public SettingsService(
        SettingsModuleDbContext db,
        SettingsResolver resolver,
        ICurrentUser currentUser,
        IAgencyMemberDirectory members,
        IOptions<PlatformOptions> platform,
        TimeProvider timeProvider,
        IFileStore files,
        ITenantContext tenant)
    {
        _files = files;
        _tenant = tenant;
        _db = db;
        _resolver = resolver;
        _currentUser = currentUser;
        _members = members;
        _platform = platform;
        _timeProvider = timeProvider;
    }

    public async Task<SettingsResponse> GetAsync(CancellationToken ct)
    {
        var resolved = await _resolver.ResolveAsync(includeAgency: true, ct);
        var items = resolved.Where(r => r.Definition.Scope == SettingScope.Agency).Select(ToItem).ToList();
        return new SettingsResponse(SettingsCatalog.Groups, items);
    }

    public async Task<AppearanceResponse> AppearanceAsync(CancellationToken ct)
    {
        var resolved = await _resolver.ResolveAsync(includeAgency: true, ct);
        string Value(string key) => resolved.First(r => r.Definition.Key == key).Value;
        var color = Value(SettingKeys.AccentColor);
        return new AppearanceResponse(string.IsNullOrEmpty(color) ? null : color, Value(SettingKeys.DefaultTheme), Value(SettingKeys.TimeZone));
    }

    public async Task<SettingsResponse> UpdateAsync(UpdateSettingsRequest request, CancellationToken ct)
    {
        var input = request.Values ?? new Dictionary<string, string?>();
        var resolved = (await _resolver.ResolveAsync(includeAgency: true, ct)).ToDictionary(r => r.Definition.Key);
        var errors = new List<ValidationFailure>();
        var changes = new Dictionary<string, string?>();

        foreach (var (key, raw) in input)
        {
            if (!resolved.TryGetValue(key, out var setting) || setting.Definition.Scope != SettingScope.Agency)
            {
                errors.Add(new ValidationFailure($"values.{key}", "Bilinmeyen ya da değiştirilemeyen ayar."));
                continue;
            }

            var error = SettingsCatalog.Normalize(setting.Definition, raw, setting.Min ?? int.MinValue, setting.Max ?? int.MaxValue, out var value);
            if (error is not null)
            {
                errors.Add(new ValidationFailure($"values.{key}", error));
            }
            else
            {
                changes[key] = value;
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var now = _timeProvider.GetUtcNow();
        var existing = await _db.Values.ToDictionaryAsync(v => v.Key, ct);
        foreach (var (key, value) in changes)
        {
            existing.TryGetValue(key, out var row);
            if (!string.Equals(row?.Value, value, StringComparison.Ordinal))
            {
                _db.Audit.Add(new SettingAuditEntry(key, row?.Value, value, now, _currentUser.UserId));
            }

            if (value is null)
            {
                if (row is not null)
                {
                    _db.Values.Remove(row);
                }
            }
            else if (row is null)
            {
                _db.Values.Add(new AgencySettingValue(key, value, now, _currentUser.UserId));
            }
            else
            {
                row.Set(value, now, _currentUser.UserId);
            }
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            throw new ConflictException("The settings were changed by someone else at the same time; reload and try again.");
        }

        return await GetAsync(ct);
    }

    /// <summary>Stores the agency logo (PNG or JPEG, at most 512 KB). The type comes from the file's content; SVG is refused.</summary>
    public async Task SaveLogoAsync(Stream content, string? fileName, CancellationToken ct)
    {
        var name = FileSniffer.CleanName(fileName);
        using var whole = new MemoryStream();
        await content.CopyToAsync(whole, ct);
        if (whole.Length is 0 or > MaxLogoBytes)
        {
            throw new ValidationException([new ValidationFailure("logo", $"Logo en fazla {MaxLogoBytes / 1024} KB olabilir.")]);
        }

        var header = whole.GetBuffer().AsSpan(0, (int)Math.Min(whole.Length, FileSniffer.HeaderLength));
        if (FileSniffer.Detect(header, name) is not { } kind || !FileSniffer.IsImage(kind))
        {
            throw new ValidationException([new ValidationFailure("logo", "Logo PNG ya da JPG olmalı.")]);
        }

        whole.Position = 0;
        var agencyId = _tenant.AgencyId ?? throw new InvalidOperationException("No tenant.");
        var had = await _files.InfoAsync(agencyId, FileAreas.Logo, FileAreas.LogoId, ct) is not null;
        await _files.SaveAsync(agencyId, FileAreas.Logo, FileAreas.LogoId, whole, new StoredFileInfo(name, FileSniffer.ContentType(kind), whole.Length), ct);
        _db.Audit.Add(new SettingAuditEntry(LogoKey, had ? "var" : null, "yüklendi", _timeProvider.GetUtcNow(), _currentUser.UserId));
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteLogoAsync(CancellationToken ct)
    {
        var agencyId = _tenant.AgencyId ?? throw new InvalidOperationException("No tenant.");
        if (await _files.InfoAsync(agencyId, FileAreas.Logo, FileAreas.LogoId, ct) is null)
        {
            return;
        }

        _files.Delete(agencyId, FileAreas.Logo, FileAreas.LogoId);
        _db.Audit.Add(new SettingAuditEntry(LogoKey, "var", null, _timeProvider.GetUtcNow(), _currentUser.UserId));
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>The logo, or null when the agency has none. The caller disposes the stream.</summary>
    public async Task<(Stream Content, StoredFileInfo Info)?> OpenLogoAsync(CancellationToken ct) =>
        await _files.OpenAsync(_tenant.AgencyId ?? throw new InvalidOperationException("No tenant."), FileAreas.Logo, FileAreas.LogoId, ct);

    /// <summary>The most recent changes of this agency's settings (newest first), with the person's name and the setting's label.</summary>
    public async Task<IReadOnlyList<SettingAuditItem>> AuditAsync(CancellationToken ct)
    {
        var rows = await _db.Audit.AsNoTracking().OrderByDescending(a => a.ChangedAtUtc).ThenBy(a => a.Id).Take(AuditLimit).ToListAsync(ct);
        var names = (await _members.GetActiveMembersAsync(ct)).ToDictionary(m => m.UserId, m => m.DisplayName);
        var labels = SettingsCatalog.All.ToDictionary(d => d.Key, d => d.Label);
        labels[LogoKey] = "Logo";
        return rows.Select(r => new SettingAuditItem(
            r.Key,
            labels.GetValueOrDefault(r.Key, r.Key),
            r.OldValue,
            r.NewValue,
            r.ChangedAtUtc,
            r.ChangedBy is { } id ? names.GetValueOrDefault(id, "Eski üye") : null)).ToList();
    }

    public async Task<WhoAmIResponse> WhoAmIAsync(CancellationToken ct) => new(await IsPlatformAdminAsync(ct));

    public async Task<PlatformSettingsResponse> GetPlatformAsync(CancellationToken ct)
    {
        await EnsurePlatformAdminAsync(ct);
        var overrides = await _db.PlatformOverrides.AsNoTracking().ToDictionaryAsync(o => o.Key, ct);
        var items = SettingsCatalog.All.Select(d =>
        {
            overrides.TryGetValue(d.Key, out var o);
            return new PlatformItem(d.Key, d.Group, d.Label, d.Description, d.Type, d.Scope, d.Unit, d.Options, d.Min, d.Max, d.Default, o?.DefaultValue, o?.MinValue, o?.MaxValue);
        }).ToList();
        return new PlatformSettingsResponse(SettingsCatalog.Groups, items);
    }

    public async Task<PlatformSettingsResponse> UpdatePlatformAsync(UpdatePlatformRequest request, CancellationToken ct)
    {
        await EnsurePlatformAdminAsync(ct);
        var errors = new List<ValidationFailure>();
        var changes = new List<(string Key, string? Default, int? Min, int? Max)>();

        foreach (var change in request.Items ?? [])
        {
            var d = SettingsCatalog.Find(change.Key);
            if (d is null)
            {
                errors.Add(new ValidationFailure($"items.{change.Key}", "Bilinmeyen ayar."));
                continue;
            }

            var min = change.Min;
            var max = change.Max;
            if (d.Type != SettingType.Int || d.Scope == SettingScope.Platform)
            {
                if (min is not null || max is not null)
                {
                    errors.Add(new ValidationFailure($"items.{d.Key}", $"\"{d.Label}\" için alt/üst sınır belirlenemez."));
                    continue;
                }
            }
            else
            {
                if (min is not null && (min < d.Min || min > d.Max))
                {
                    errors.Add(new ValidationFailure($"items.{d.Key}.min", $"\"{d.Label}\" alt sınırı {d.Min} ile {d.Max} arasında olmalı."));
                }

                if (max is not null && (max < d.Min || max > d.Max))
                {
                    errors.Add(new ValidationFailure($"items.{d.Key}.max", $"\"{d.Label}\" üst sınırı {d.Min} ile {d.Max} arasında olmalı."));
                }

                if (min is not null && max is not null && min > max)
                {
                    errors.Add(new ValidationFailure($"items.{d.Key}.min", $"\"{d.Label}\" alt sınırı üst sınırdan büyük olamaz."));
                }
            }

            var lo = Math.Max(d.Min ?? int.MinValue, min ?? int.MinValue);
            var hi = Math.Min(d.Max ?? int.MaxValue, max ?? int.MaxValue);
            var error = SettingsCatalog.Normalize(d, change.DefaultValue, lo, hi, out var value);
            if (error is not null)
            {
                errors.Add(new ValidationFailure($"items.{d.Key}.defaultValue", error));
            }

            changes.Add((d.Key, value, min, max));
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var now = _timeProvider.GetUtcNow();
        var existing = await _db.PlatformOverrides.ToDictionaryAsync(o => o.Key, ct);
        foreach (var (key, defaultValue, min, max) in changes)
        {
            existing.TryGetValue(key, out var row);
            var before = row is null ? null : DescribePlatformValue(row.DefaultValue, row.MinValue, row.MaxValue);
            var after = DescribePlatformValue(defaultValue, min, max);
            if (!string.Equals(before, after, StringComparison.Ordinal))
            {
                _db.PlatformAudit.Add(new PlatformSettingAuditEntry(key, before, after, now, _currentUser.UserId));
            }

            if (defaultValue is null && min is null && max is null)
            {
                if (row is not null)
                {
                    _db.PlatformOverrides.Remove(row);
                }

                continue;
            }

            if (row is null)
            {
                row = new PlatformSettingOverride(key);
                _db.PlatformOverrides.Add(row);
            }

            row.Set(defaultValue, min, max, now, _currentUser.UserId);
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            throw new ConflictException("The platform settings were changed by someone else at the same time; reload and try again.");
        }

        return await GetPlatformAsync(ct);
    }

    /// <summary>"varsayılan 200 · alt 30 · üst 300" for the parts that are set; null when none is.</summary>
    internal static string? DescribePlatformValue(string? defaultValue, int? min, int? max)
    {
        var parts = new List<string>();
        if (defaultValue is not null)
        {
            parts.Add($"varsayılan {defaultValue}");
        }

        if (min is not null)
        {
            parts.Add($"alt {min.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (max is not null)
        {
            parts.Add($"üst {max.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>Changes of platform defaults and bounds (newest first). Platform administrators only.</summary>
    public async Task<IReadOnlyList<SettingAuditItem>> PlatformAuditAsync(CancellationToken ct)
    {
        await EnsurePlatformAdminAsync(ct);
        var rows = await _db.PlatformAudit.AsNoTracking().OrderByDescending(a => a.ChangedAtUtc).ThenBy(a => a.Id).Take(AuditLimit).ToListAsync(ct);
        var names = (await _members.GetActiveMembersAsync(ct)).ToDictionary(m => m.UserId, m => m.DisplayName);
        var labels = SettingsCatalog.All.ToDictionary(d => d.Key, d => d.Label);
        return rows.Select(r => new SettingAuditItem(
            r.Key,
            labels.GetValueOrDefault(r.Key, r.Key),
            r.OldValue,
            r.NewValue,
            r.ChangedAtUtc,
            r.ChangedBy is { } id ? names.GetValueOrDefault(id, "Platform yöneticisi") : null)).ToList();
    }

    private async Task<bool> IsPlatformAdminAsync(CancellationToken ct)
    {
        var emails = _platform.Value.AdminEmails;
        if (emails.Length == 0 || _currentUser.UserId is not { } me)
        {
            return false;
        }

        var contact = (await _members.GetActiveMembersAsync(ct)).FirstOrDefault(m => m.UserId == me);
        return contact is not null && emails.Any(e => string.Equals(e?.Trim(), contact.Email, StringComparison.OrdinalIgnoreCase));
    }

    private async Task EnsurePlatformAdminAsync(CancellationToken ct)
    {
        if (!await IsPlatformAdminAsync(ct))
        {
            throw new ForbiddenAccessException("Only platform administrators can change platform settings.");
        }
    }

    private static SettingItem ToItem(ResolvedSetting r) =>
        new(r.Definition.Key, r.Definition.Group, r.Definition.Label, r.Definition.Description, r.Definition.Type, r.Definition.Unit, r.Definition.Options,
            r.Min, r.Max, r.Default, r.Value, r.AgencyValue is not null);
}
