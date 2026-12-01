using AgencyHub.Infrastructure.Files;

namespace AgencyHub.UnitTests.Infrastructure;

public sealed class FileSnifferTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0];
    private static readonly byte[] Pdf = "%PDF-1.7\n"u8.ToArray();
    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04, 0, 0, 0, 0];

    [Theory]
    [InlineData("logo.png", UploadKind.Png)]
    [InlineData("LOGO.PNG", UploadKind.Png)]
    public void Png_is_recognised_by_content_and_extension(string name, UploadKind expected) => Assert.Equal(expected, FileSniffer.Detect(Png, name));

    [Fact]
    public void Each_accepted_type_needs_matching_content_and_extension()
    {
        Assert.Equal(UploadKind.Jpeg, FileSniffer.Detect(Jpeg, "foto.jpg"));
        Assert.Equal(UploadKind.Jpeg, FileSniffer.Detect(Jpeg, "foto.JPEG"));
        Assert.Equal(UploadKind.Pdf, FileSniffer.Detect(Pdf, "cv.pdf"));
        Assert.Equal(UploadKind.Docx, FileSniffer.Detect(Zip, "teklif.docx"));
        Assert.Equal(UploadKind.Xlsx, FileSniffer.Detect(Zip, "liste.xlsx"));
    }

    [Theory]
    [InlineData("zararli.html")]
    [InlineData("logo.svg")]
    [InlineData("kod.js")]
    [InlineData("arsiv.zip")]
    [InlineData("uzantisiz")]
    public void Other_extensions_are_refused_even_with_accepted_content(string name)
    {
        Assert.Null(FileSniffer.Detect(Png, name));
        Assert.Null(FileSniffer.Detect(Zip, name));
    }

    [Fact]
    public void A_name_that_lies_about_the_content_is_refused()
    {
        Assert.Null(FileSniffer.Detect(Png, "resim.pdf")); // PNG bytes, PDF name
        Assert.Null(FileSniffer.Detect(Pdf, "belge.png"));
        Assert.Null(FileSniffer.Detect(Jpeg, "foto.png"));
        Assert.Null(FileSniffer.Detect("<svg xmlns='http://www.w3.org/2000/svg'/>"u8, "logo.png")); // markup renamed to .png
        Assert.Null(FileSniffer.Detect("<script>alert(1)</script>"u8, "x.jpg"));
        Assert.Null(FileSniffer.Detect(ReadOnlySpan<byte>.Empty, "bos.png"));
    }

    [Fact]
    public void Content_types_come_from_the_server_and_only_images_count_as_images()
    {
        Assert.Equal("image/png", FileSniffer.ContentType(UploadKind.Png));
        Assert.Equal("image/jpeg", FileSniffer.ContentType(UploadKind.Jpeg));
        Assert.Equal("application/pdf", FileSniffer.ContentType(UploadKind.Pdf));
        Assert.True(FileSniffer.IsImage(UploadKind.Jpeg));
        Assert.False(FileSniffer.IsImage(UploadKind.Pdf));
        Assert.False(FileSniffer.IsImage(UploadKind.Docx));
    }

    [Theory]
    [InlineData("C:\\Users\\x\\cv.pdf", "cv.pdf")]
    [InlineData("../../etc/passwd.pdf", "passwd.pdf")]
    [InlineData("a<b>c\"d&e|f:g*h?.png", "abcdefgh.png")]
    [InlineData("", "dosya")]
    [InlineData(null, "dosya")]
    [InlineData("   ", "dosya")]
    public void Names_are_cleaned_for_display(string? input, string expected) => Assert.Equal(expected, FileSniffer.CleanName(input));

    [Fact]
    public void Long_names_are_shortened_but_keep_their_extension()
    {
        var cleaned = FileSniffer.CleanName(new string('a', 300) + ".pdf");

        Assert.Equal(100, cleaned.Length);
        Assert.EndsWith(".pdf", cleaned, StringComparison.Ordinal);
    }
}
