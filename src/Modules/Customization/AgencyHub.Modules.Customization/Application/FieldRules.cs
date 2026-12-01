using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AgencyHub.Modules.Customization.Contracts;

namespace AgencyHub.Modules.Customization.Application;

internal static class CustomizationJson
{
    public static readonly JsonSerializerOptions Options = Create();

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Empty JSON document.");

    public static Dictionary<string, string?> ReadValues(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string?>>(json, Options) ?? [];

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

/// <summary>Keys, types and value rules shared by custom fields and form fields. Messages are Turkish (shown to users).</summary>
internal static partial class FieldRules
{
    public const int TextMaxLength = 200;
    public const int LongTextMaxLength = 4000;
    public const int MaxOptions = 30;
    public const int OptionMaxLength = 60;

    public static readonly IReadOnlyList<string> CustomFieldTypeList =
    [
        CustomFieldTypes.Text, CustomFieldTypes.LongText, CustomFieldTypes.Number, CustomFieldTypes.Date, CustomFieldTypes.Choice, CustomFieldTypes.Checkbox,
    ];

    public static readonly IReadOnlyList<string> FormFieldTypeList =
    [
        CustomFieldTypes.Text, CustomFieldTypes.LongText, CustomFieldTypes.Email, CustomFieldTypes.Phone, CustomFieldTypes.Number,
        CustomFieldTypes.Date, CustomFieldTypes.Choice, CustomFieldTypes.Checkbox, CustomFieldTypes.File,
    ];

    /// <summary>
    /// A stable key from a Turkish label: "Sözleşme bitiş tarihi" → "sozlesmeBitisTarihi". Letters and digits only,
    /// so it can be used as an Akış Stüdyosu {{placeholder}}.
    /// </summary>
    public static string KeyFromLabel(string label, int maxLength = 30)
    {
        var builder = new StringBuilder();
        var upperNext = false;
        foreach (var raw in label.Trim())
        {
            var c = Fold(raw);
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (builder.Length == 0 && char.IsDigit(c))
                {
                    builder.Append('f');
                }

                builder.Append(upperNext && builder.Length > 0 ? char.ToUpperInvariant(c) : c);
                upperNext = false;
            }
            else
            {
                upperNext = true;
            }

            if (builder.Length >= maxLength)
            {
                break;
            }
        }

        return builder.Length == 0 ? "alan" : builder.ToString();
    }

    /// <summary>"key", "key2", "key3"… until it is not taken.</summary>
    public static string Unique(string key, IReadOnlyCollection<string> taken, int maxLength = 30)
    {
        var candidate = key;
        for (var i = 2; taken.Contains(candidate, StringComparer.OrdinalIgnoreCase); i++)
        {
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            candidate = (key.Length + suffix.Length > maxLength ? key[..(maxLength - suffix.Length)] : key) + suffix;
        }

        return candidate;
    }

    public static bool IsValidKey(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>Cleans a list of options; returns an error message or null.</summary>
    public static string? NormalizeOptions(string type, IReadOnlyList<string>? options, out List<string> cleaned)
    {
        cleaned = (options ?? []).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (type != CustomFieldTypes.Choice)
        {
            cleaned = [];
            return null;
        }

        if (cleaned.Count == 0)
        {
            return "Seçimli alan için en az bir seçenek girin.";
        }

        if (cleaned.Count > MaxOptions)
        {
            return $"En fazla {MaxOptions} seçenek eklenebilir.";
        }

        return cleaned.Any(o => o.Length > OptionMaxLength) ? $"Her seçenek en fazla {OptionMaxLength} karakter olabilir." : null;
    }

    /// <summary>Validates and normalizes one value. Empty input becomes null.</summary>
    /// <returns>Error message, or null when valid.</returns>
    public static string? Normalize(string label, string type, bool required, IReadOnlyList<string> options, string? input, out string? value)
    {
        value = string.IsNullOrWhiteSpace(input) ? null : input.Trim();
        if (type == CustomFieldTypes.Checkbox)
        {
            value = value is null ? null : value.Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : value.Equals("false", StringComparison.OrdinalIgnoreCase) ? "false" : value;
            if (required && value != "true")
            {
                return $"\"{label}\" işaretlenmeli.";
            }
        }

        if (value is null)
        {
            return required ? $"\"{label}\" zorunlu." : null;
        }

        switch (type)
        {
            case CustomFieldTypes.Text when value.Length > TextMaxLength:
                return $"\"{label}\" en fazla {TextMaxLength} karakter olabilir.";
            case CustomFieldTypes.LongText when value.Length > LongTextMaxLength:
                return $"\"{label}\" en fazla {LongTextMaxLength} karakter olabilir.";
            case CustomFieldTypes.Number:
                // "1.234,5" (Turkish) and "1234.5" (browser number input) are both accepted.
                // "1.250" with dot groups of three is a Turkish thousands separator, not 1,25.
                var text = value.Contains(',', StringComparison.Ordinal) || ThousandsPattern().IsMatch(value)
                    ? value.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.')
                    : value;
                if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) || Math.Abs(number) > 1_000_000_000_000m)
                {
                    return $"\"{label}\" için bir sayı girin.";
                }

                value = number.ToString("0.##########", CultureInfo.InvariantCulture);
                return null;
            case CustomFieldTypes.Date:
                if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return $"\"{label}\" için geçerli bir tarih seçin.";
                }

                value = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return null;
            case CustomFieldTypes.Choice:
                var given = value;
                var match = options.FirstOrDefault(o => string.Equals(o, given, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    return $"\"{label}\" için listeden bir değer seçin.";
                }

                value = match;
                return null;
            case CustomFieldTypes.Checkbox when value is not ("true" or "false"):
                return $"\"{label}\" için evet ya da hayır seçin.";
            case CustomFieldTypes.File:
                // The visitor sends the id of a file uploaded before; the service swaps it for "id|name" once the file is checked.
                if (!Guid.TryParseExact(value, "N", out var fileId))
                {
                    return $"\"{label}\" için dosyayı yeniden yükleyin.";
                }

                value = fileId.ToString("N");
                return null;
            case CustomFieldTypes.Email when value.Length > 254 || !EmailPattern().IsMatch(value):
                return $"\"{label}\" için geçerli bir e-posta adresi girin.";
            case CustomFieldTypes.Phone when value.Length > 30 || !PhonePattern().IsMatch(value):
                return $"\"{label}\" için geçerli bir telefon numarası girin.";
        }

        return null;
    }

    /// <summary>A stored file answer is "id|name" (32 hex digits, a bar, the cleaned file name).</summary>
    public static bool TryParseFile(string? value, out Guid id, out string name)
    {
        id = Guid.Empty;
        name = string.Empty;
        if (value is null || value.Length < 34 || value[32] != '|' || !Guid.TryParseExact(value.AsSpan(0, 32), "N", out id))
        {
            return false;
        }

        name = value[33..];
        return true;
    }

    /// <summary>Human-readable value: dd.MM.yyyy for dates, Evet/Hayır for checkboxes, the file name for files.</summary>
    public static string Display(string type, string? value) => type switch
    {
        _ when string.IsNullOrEmpty(value) => string.Empty,
        CustomFieldTypes.File => TryParseFile(value, out _, out var fileName) ? fileName : string.Empty,
        CustomFieldTypes.Checkbox => value == "true" ? "Evet" : "Hayır",
        CustomFieldTypes.Date when DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) =>
            d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        _ => value!,
    };

    private static char Fold(char c) => char.ToLowerInvariant(c) switch
    {
        'ç' => 'c',
        'ğ' => 'g',
        'ı' or 'i' or 'İ' => 'i',
        'ö' => 'o',
        'ş' => 's',
        'ü' => 'u',
        'â' => 'a',
        'î' => 'i',
        'û' => 'u',
        var other => other,
    };

    [GeneratedRegex(@"^-?\d{1,3}(\.\d{3})+$", RegexOptions.CultureInvariant)]
    private static partial Regex ThousandsPattern();

    [GeneratedRegex("^[a-z][A-Za-z0-9]{0,29}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^[0-9+()\-\s]{5,30}$", RegexOptions.CultureInvariant)]
    private static partial Regex PhonePattern();
}
