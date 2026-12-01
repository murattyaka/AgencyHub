using System.Text.Json;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.Files;

public sealed class FileStorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>
    /// Folder for uploaded files (form attachments, agency logos). Empty = App_Data/files next to the application.
    /// In production point it OUTSIDE the web root and back it up with the database.
    /// </summary>
    public string? RootPath { get; set; }
}

/// <summary>The fixed storage areas of an agency. Nothing else is accepted as an area name.</summary>
public static class FileAreas
{
    /// <summary>Uploaded by a visitor, not yet part of a submission; removed after a day.</summary>
    public const string Pending = "pending";

    /// <summary>Attachments of stored form submissions.</summary>
    public const string FormFiles = "forms";

    /// <summary>The agency logo (a single file).</summary>
    public const string Logo = "logo";

    /// <summary>The logo area holds exactly one file, under this id.</summary>
    public static readonly Guid LogoId = new("00000000-0000-0000-0000-000000000001");

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Pending, FormFiles, Logo };
}

/// <param name="Name">Original file name, already cleaned (no path, no control characters).</param>
/// <param name="ContentType">Decided by the server from the file's content, never taken from the client.</param>
/// <param name="Size">Bytes.</param>
public sealed record StoredFileInfo(string Name, string ContentType, long Size);

/// <summary>
/// Tenant-separated file storage on the server disk (ADR-052). Files live at {root}/{agency}/{area}/{id}; the id is
/// a GUID and the area comes from <see cref="FileAreas"/>, so a path can never be steered outside an agency's folder.
/// </summary>
public interface IFileStore
{
    Task SaveAsync(Guid agencyId, string area, Guid id, Stream content, StoredFileInfo info, CancellationToken cancellationToken);

    /// <summary>The file and its details; null when it does not exist. The caller disposes the stream.</summary>
    Task<(Stream Content, StoredFileInfo Info)?> OpenAsync(Guid agencyId, string area, Guid id, CancellationToken cancellationToken);

    Task<StoredFileInfo?> InfoAsync(Guid agencyId, string area, Guid id, CancellationToken cancellationToken);

    /// <summary>Moves a file to another area of the same agency. Returns false when it does not exist.</summary>
    bool Move(Guid agencyId, string fromArea, string toArea, Guid id);

    void Delete(Guid agencyId, string area, Guid id);

    int Count(Guid agencyId, string area);

    /// <summary>Deletes files of an area that are older than <paramref name="age"/>; returns how many.</summary>
    int DeleteOlderThan(Guid agencyId, string area, TimeSpan age);
}

internal sealed class DiskFileStore : IFileStore
{
    private const string DataExtension = ".bin";
    private const string InfoExtension = ".json";

    private readonly string _root;

    public DiskFileStore(IOptions<FileStorageOptions> options)
    {
        var configured = options.Value.RootPath;
        _root = Path.GetFullPath(string.IsNullOrWhiteSpace(configured) ? Path.Combine(AppContext.BaseDirectory, "App_Data", "files") : configured);
    }

    public async Task SaveAsync(Guid agencyId, string area, Guid id, Stream content, StoredFileInfo info, CancellationToken cancellationToken)
    {
        var folder = Folder(agencyId, area);
        Directory.CreateDirectory(folder);
        await using (var file = new FileStream(Data(folder, id), FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await content.CopyToAsync(file, cancellationToken);
        }

        await File.WriteAllTextAsync(Info(folder, id), JsonSerializer.Serialize(info), cancellationToken);
    }

    public async Task<(Stream Content, StoredFileInfo Info)?> OpenAsync(Guid agencyId, string area, Guid id, CancellationToken cancellationToken)
    {
        var info = await InfoAsync(agencyId, area, id, cancellationToken);
        var path = Data(Folder(agencyId, area), id);
        if (info is null || !File.Exists(path))
        {
            return null;
        }

        return (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true), info);
    }

    public async Task<StoredFileInfo?> InfoAsync(Guid agencyId, string area, Guid id, CancellationToken cancellationToken)
    {
        var path = Info(Folder(agencyId, area), id);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StoredFileInfo>(await File.ReadAllTextAsync(path, cancellationToken));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool Move(Guid agencyId, string fromArea, string toArea, Guid id)
    {
        var from = Folder(agencyId, fromArea);
        var to = Folder(agencyId, toArea);
        if (!File.Exists(Data(from, id)) || !File.Exists(Info(from, id)))
        {
            return false;
        }

        Directory.CreateDirectory(to);
        File.Move(Data(from, id), Data(to, id), overwrite: true);
        File.Move(Info(from, id), Info(to, id), overwrite: true);
        return true;
    }

    public void Delete(Guid agencyId, string area, Guid id)
    {
        var folder = Folder(agencyId, area);
        File.Delete(Data(folder, id));
        File.Delete(Info(folder, id));
    }

    public int Count(Guid agencyId, string area)
    {
        var folder = Folder(agencyId, area);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*" + DataExtension).Count() : 0;
    }

    public int DeleteOlderThan(Guid agencyId, string area, TimeSpan age)
    {
        var folder = Folder(agencyId, area);
        if (!Directory.Exists(folder))
        {
            return 0;
        }

        var limit = DateTime.UtcNow - age;
        var removed = 0;
        foreach (var path in Directory.EnumerateFiles(folder, "*" + DataExtension).Where(p => File.GetLastWriteTimeUtc(p) < limit).ToList())
        {
            File.Delete(path);
            File.Delete(Path.ChangeExtension(path, InfoExtension));
            removed++;
        }

        return removed;
    }

    private string Folder(Guid agencyId, string area)
    {
        if (agencyId == Guid.Empty || !FileAreas.All.Contains(area))
        {
            throw new ArgumentException("Unknown agency or storage area.", nameof(area));
        }

        return Path.Combine(_root, agencyId.ToString("N"), area);
    }

    private static string Data(string folder, Guid id) => Path.Combine(folder, id.ToString("N") + DataExtension);

    private static string Info(string folder, Guid id) => Path.Combine(folder, id.ToString("N") + InfoExtension);
}
