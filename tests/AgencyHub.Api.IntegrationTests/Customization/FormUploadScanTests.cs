using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Files;
using AgencyHub.Modules.Customization.Application;
using AgencyHub.Modules.Customization.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Api.IntegrationTests.Customization;

/// <summary>With an antivirus configured, infected files are refused and an unreachable scanner never lets a file through (ADR-053).</summary>
public sealed class FormUploadScanTests : IDisposable
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ah-scan-" + Guid.NewGuid().ToString("N"));
    private readonly ApiFactory _factory;

    public FormUploadScanTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(
            database.ConnectionString,
            settings: new Dictionary<string, string?> { ["Storage:RootPath"] = _root },
            configureTestServices: services => services.Replace(ServiceDescriptor.Singleton<IMalwareScanner>(new FakeScanner())));
    }

    public void Dispose()
    {
        _factory.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // best effort: the temp folder is cleaned by the OS anyway
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_files_the_scanner_calls_clean_are_stored()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var anonymous = _factory.CreateClient();
        var form = await (await owner.Http.PostJsonAsync("/api/v1/forms", new FormRequest(
            "Taramalı form", null,
            [new FormFieldDefinition("ad", "Ad", CustomFieldTypes.Text, true, null, null), new FormFieldDefinition("cv", "Özgeçmiş", CustomFieldTypes.File, false, null, null)],
            null, false, null, true))).ReadAsync<FormResponse>();
        var path = $"/api/v1/public/forms/{form.PublicToken}/files";

        using var clean = await UploadAsync(anonymous, path, "temiz.png", "CLEAN");
        using var infected = await UploadAsync(anonymous, path, "virus.png", "EICAR");
        using var down = await UploadAsync(anonymous, path, "bekle.png", "DOWN");

        Assert.Equal(HttpStatusCode.OK, clean.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, infected.StatusCode);
        Assert.Contains("güvenlik taramasından", await infected.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode); // not known to be clean: not stored

        using var scope = _factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        Assert.Equal(1, store.Count(owner.User.AgencyId, FileAreas.Pending)); // only the clean one
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient http, string path, string name, string marker)
    {
        var file = new ByteArrayContent([.. PngHeader, .. Encoding.ASCII.GetBytes(marker)]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await http.PostAsync(path, new MultipartFormDataContent { { file, "file", name } }, Ct);
    }

    private sealed class FakeScanner : IMalwareScanner
    {
        public bool IsEnabled => true;

        public async Task<ScanResult> ScanAsync(Stream content, CancellationToken cancellationToken)
        {
            using var reader = new MemoryStream();
            await content.CopyToAsync(reader, cancellationToken);
            var text = Encoding.ASCII.GetString(reader.ToArray(), PngHeader.Length, (int)reader.Length - PngHeader.Length);
            return text switch
            {
                "EICAR" => new ScanResult(ScanOutcome.Infected, "Test-Signature"),
                "DOWN" => new ScanResult(ScanOutcome.Unavailable),
                _ => new ScanResult(ScanOutcome.Clean),
            };
        }
    }
}
