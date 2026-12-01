namespace AgencyHub.Modules.Customization.Contracts;

/// <summary>Records that can carry agency-defined custom fields (ADR-046).</summary>
public static class CustomEntityTypes
{
    public const string Client = "Client";
    public const string Project = "Project";
    public const string Task = "Task";

    public static readonly IReadOnlyList<string> All = [Client, Project, Task];
}

/// <summary>Value types of custom fields and form fields.</summary>
public static class CustomFieldTypes
{
    public const string Text = "Text";
    public const string LongText = "LongText";
    public const string Number = "Number";
    public const string Date = "Date";
    public const string Choice = "Choice";
    public const string Checkbox = "Checkbox";

    /// <summary>Form fields only.</summary>
    public const string Email = "Email";

    /// <summary>Form fields only.</summary>
    public const string Phone = "Phone";

    /// <summary>Form fields only: one uploaded file (PDF, PNG, JPG, DOCX or XLSX).</summary>
    public const string File = "File";
}

/// <param name="Key">Stable key (letters and digits; never changes when the label is renamed).</param>
/// <param name="Label">Turkish label chosen by the agency.</param>
/// <param name="Type">One of <see cref="CustomFieldTypes"/>.</param>
/// <param name="Options">Choice fields: the allowed values.</param>
public sealed record CustomFieldInfo(string Key, string Label, string Type, IReadOnlyList<string> Options);

/// <summary>Read side of custom fields for other modules (Akış Stüdyosu). Runs in the current tenant scope.</summary>
public interface ICustomFieldReader
{
    Task<IReadOnlyList<CustomFieldInfo>> DefinitionsAsync(string entityType, CancellationToken cancellationToken);

    /// <returns>Stored values of the record by field key ("true"/"false" for checkboxes, yyyy-MM-dd for dates).</returns>
    Task<IReadOnlyDictionary<string, string?>> ValuesAsync(string entityType, Guid entityId, CancellationToken cancellationToken);
}

/// <summary>List filtering by a custom field (other modules call this, e.g. the client list). Runs in the current tenant scope.</summary>
public interface ICustomFieldFinder
{
    /// <summary>Hard cap on returned ids; lists filtered beyond it show the first matches only.</summary>
    const int MaxMatches = 1000;

    /// <returns>Ids of records of <paramref name="entityType"/> whose field <paramref name="key"/> matches <paramref name="value"/>
    /// (text: case-insensitive, culture-independent contains; other types: exact). Unknown field keys match nothing.</returns>
    Task<IReadOnlyList<Guid>> FindAsync(string entityType, string key, string value, CancellationToken cancellationToken);
}

/// <summary>Called by the owning module when a client, project or task is deleted, so its custom values do not linger.</summary>
public interface ICustomValueCleaner
{
    /// <summary>Removes the record's custom values (current tenant). Safe to call when there are none.</summary>
    Task RemoveAsync(string entityType, Guid entityId, CancellationToken cancellationToken);
}

/// <param name="Id">Form id.</param>
/// <param name="Name">Form name.</param>
/// <param name="Fields">The form's fields.</param>
public sealed record FormInfo(Guid Id, string Name, IReadOnlyList<CustomFieldInfo> Fields);

/// <summary>The agency's forms, for Akış Stüdyosu's "Form gönderildi" trigger.</summary>
public interface IFormDirectory
{
    Task<IReadOnlyList<FormInfo>> ListAsync(CancellationToken cancellationToken);
}
