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

/// <param name="Id">Form id.</param>
/// <param name="Name">Form name.</param>
/// <param name="Fields">The form's fields.</param>
public sealed record FormInfo(Guid Id, string Name, IReadOnlyList<CustomFieldInfo> Fields);

/// <summary>The agency's forms, for Akış Stüdyosu's "Form gönderildi" trigger.</summary>
public interface IFormDirectory
{
    Task<IReadOnlyList<FormInfo>> ListAsync(CancellationToken cancellationToken);
}
