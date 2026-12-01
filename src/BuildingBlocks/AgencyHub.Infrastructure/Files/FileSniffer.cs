using System.Text;

namespace AgencyHub.Infrastructure.Files;

/// <summary>What the server concluded a file is, from its first bytes and its extension (never from the client's content type).</summary>
public enum UploadKind
{
    Png = 1,
    Jpeg = 2,
    Pdf = 3,
    Docx = 4,
    Xlsx = 5,
}

/// <summary>
/// Recognises the few upload types the platform accepts. SVG, HTML, scripts and archives are refused on purpose:
/// they can carry code that runs in a visitor's or an admin's browser.
/// </summary>
public static class FileSniffer
{
    /// <summary>Bytes needed to decide.</summary>
    public const int HeaderLength = 8;

    private const string DocxType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>The kind for this header and file name, or null when the type is not accepted or the name lies about the content.</summary>
    public static UploadKind? Detect(ReadOnlySpan<byte> header, string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (header.Length >= 8 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            return extension == ".png" ? UploadKind.Png : null;
        }

        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return extension is ".jpg" or ".jpeg" ? UploadKind.Jpeg : null;
        }

        if (header.Length >= 5 && header[..5].SequenceEqual("%PDF-"u8))
        {
            return extension == ".pdf" ? UploadKind.Pdf : null;
        }

        // Office files are zip containers ("PK\x03\x04"); the extension decides which one it claims to be.
        if (header.Length >= 4 && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04)
        {
            return extension switch { ".docx" => UploadKind.Docx, ".xlsx" => UploadKind.Xlsx, _ => null };
        }

        return null;
    }

    public static string ContentType(UploadKind kind) => kind switch
    {
        UploadKind.Png => "image/png",
        UploadKind.Jpeg => "image/jpeg",
        UploadKind.Pdf => "application/pdf",
        UploadKind.Docx => DocxType,
        _ => XlsxType,
    };

    public static bool IsImage(UploadKind kind) => kind is UploadKind.Png or UploadKind.Jpeg;

    /// <summary>A display-safe file name: no folders, no control or markup characters, at most 100 characters, never empty.</summary>
    public static string CleanName(string? name)
    {
        var leaf = Path.GetFileName((name ?? string.Empty).Replace('\\', '/'));
        var builder = new StringBuilder();
        foreach (var c in leaf)
        {
            if (!char.IsControl(c) && c is not ('<' or '>' or '"' or '&' or '|' or ':' or '*' or '?'))
            {
                builder.Append(c);
            }
        }

        var cleaned = builder.ToString().Trim();
        if (cleaned.Length > 100)
        {
            var extension = Path.GetExtension(cleaned);
            cleaned = cleaned[..(100 - extension.Length)] + extension;
        }

        return cleaned.Length == 0 ? "dosya" : cleaned;
    }
}
