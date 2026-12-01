using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AgencyHub.Api.IntegrationTests.Infrastructure;
using AgencyHub.Infrastructure.Files;
using AgencyHub.Modules.Customization.Application;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Settings.Application;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.SharedKernel.Pagination;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Api.IntegrationTests.Customization;

/// <summary>Form attachments, the agency logo and the settings change history (ADR-052) against real storage in a temp folder.</summary>
public sealed class FormFilesAndLogoTests : IDisposable
{
    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ah-files-" + Guid.NewGuid().ToString("N"));
    private readonly ApiFactory _factory;

    public FormFilesAndLogoTests(SqlServerTestDatabase database)
    {
        _factory = new ApiFactory(database.ConnectionString, settings: new Dictionary<string, string?> { ["Storage:RootPath"] = _root });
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
    public async Task A_visitor_attaches_a_file_the_admin_downloads_it_and_it_disappears_with_the_form()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var other = await _factory.CreateAgencyUserClientAsync();
        using var anonymous = _factory.CreateClient();
        var form = await CreateFormAsync(owner.Http, withFile: true);
        var noFileForm = await CreateFormAsync(owner.Http, withFile: false);
        var path = $"/api/v1/public/forms/{form.PublicToken}";

        using var uploaded = await UploadAsync(anonymous, $"{path}/files", "cv.png", PngBytes);
        var upload = await uploaded.ReadAsync<PublicUploadResponse>();
        using var asHtml = await UploadAsync(anonymous, $"{path}/files", "kotu.html", "<script>alert(1)</script>"u8.ToArray());
        using var lyingName = await UploadAsync(anonymous, $"{path}/files", "resim.pdf", PngBytes); // PNG content, PDF name
        using var noFileQuestion = await UploadAsync(anonymous, $"/api/v1/public/forms/{noFileForm.PublicToken}/files", "cv.png", PngBytes);
        using var tooBig = await UploadAsync(anonymous, $"{path}/files", "buyuk.png", [.. PngBytes, .. new byte[PublicFormService.MaxFileBytes + 10]]);

        using var unknownId = await PostAsync(anonymous, path, $$$"""{"values":{"ad":"Ece","cv":"{{{Guid.NewGuid():N}}}"}}""");
        using var sent = await PostAsync(anonymous, path, $$$"""{"values":{"ad":"Ece","cv":"{{{upload.FileId:N}}}"}}""");
        using var reused = await PostAsync(anonymous, path, $$$"""{"values":{"ad":"Ece","cv":"{{{upload.FileId:N}}}"}}"""); // the file now belongs to the first answer

        var submissions = await (await owner.Http.GetPathAsync($"/api/v1/forms/{form.Id}/submissions")).ReadAsync<PagedResult<SubmissionResponse>>();
        var submission = Assert.Single(submissions.Items);
        var attachment = submission.Answers.Single(a => a.Label == "Özgeçmiş");
        var downloadPath = $"/api/v1/forms/{form.Id}/submissions/{submission.Id}/files/{attachment.FileId}";
        using var download = await owner.Http.GetPathAsync(downloadPath);
        using var foreign = await other.Http.GetPathAsync(downloadPath);
        using var wrongSubmission = await owner.Http.GetPathAsync($"/api/v1/forms/{form.Id}/submissions/{Guid.NewGuid()}/files/{attachment.FileId}");
        using var anonymousDownload = await anonymous.GetAsync(downloadPath, Ct);

        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        Assert.Equal("cv.png", upload.Name);
        Assert.Equal(HttpStatusCode.BadRequest, asHtml.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, lyingName.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, noFileQuestion.StatusCode);
        Assert.True(tooBig.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal(HttpStatusCode.BadRequest, unknownId.StatusCode);
        Assert.Contains("values.cv", await unknownId.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);

        Assert.Equal("cv.png", attachment.Value);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("image/png", download.Content.Headers.ContentType?.MediaType); // decided by the server
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(PngBytes, await download.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode); // another agency's form does not exist for them
        Assert.Equal(HttpStatusCode.NotFound, wrongSubmission.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousDownload.StatusCode);

        // The files belong to the answers: deleting the form deletes them.
        using var scope = _factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        Assert.NotNull(await store.InfoAsync(owner.User.AgencyId, FileAreas.FormFiles, attachment.FileId!.Value, Ct));
        (await owner.Http.DeletePathAsync($"/api/v1/forms/{form.Id}")).EnsureSuccessStatusCode();
        Assert.Null(await store.InfoAsync(owner.User.AgencyId, FileAreas.FormFiles, attachment.FileId.Value, Ct));
    }

    [Fact]
    public async Task The_agency_logo_is_set_by_admins_and_shown_on_public_forms()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var anonymous = _factory.CreateClient();
        var form = await CreateFormAsync(owner.Http, withFile: false);
        var publicPath = $"/api/v1/public/forms/{form.PublicToken}";

        using var before = await anonymous.GetAsync($"{publicPath}/logo", Ct);
        var shownBefore = await (await anonymous.GetAsync(publicPath, Ct)).ReadAsync<PublicFormResponse>();
        using var byMember = await member.Http.PutAsync("/api/v1/settings/logo", Multipart("logo.png", PngBytes), Ct);
        using var svg = await owner.Http.PutAsync("/api/v1/settings/logo", Multipart("logo.svg", "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray()), Ct);
        using var tooBig = await owner.Http.PutAsync("/api/v1/settings/logo", Multipart("logo.png", [.. PngBytes, .. new byte[SettingsService.MaxLogoBytes]]), Ct);
        using var saved = await owner.Http.PutAsync("/api/v1/settings/logo", Multipart("logo.png", PngBytes), Ct);

        var shownAfter = await (await anonymous.GetAsync(publicPath, Ct)).ReadAsync<PublicFormResponse>();
        using var publicLogo = await anonymous.GetAsync($"{publicPath}/logo", Ct);
        using var memberLogo = await member.Http.GetPathAsync("/api/v1/settings/logo");
        using var otherAgency = await _factory.CreateAgencyUserClientAsync();
        using var otherLogo = await otherAgency.Http.GetPathAsync("/api/v1/settings/logo");

        (await owner.Http.DeletePathAsync("/api/v1/settings/logo")).EnsureSuccessStatusCode();
        using var afterDelete = await anonymous.GetAsync($"{publicPath}/logo", Ct);

        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        Assert.False(shownBefore.HasLogo);
        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, svg.StatusCode);
        Assert.True(tooBig.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.True(shownAfter.HasLogo);
        Assert.Equal(HttpStatusCode.OK, publicLogo.StatusCode);
        Assert.Equal("image/png", publicLogo.Content.Headers.ContentType?.MediaType);
        Assert.Equal(PngBytes, await publicLogo.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, memberLogo.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherLogo.StatusCode); // logos never cross agencies
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
    }

    [Fact]
    public async Task Setting_and_logo_changes_are_kept_in_a_history_only_admins_can_read()
    {
        using var owner = await _factory.CreateAgencyUserClientAsync();
        using var member = await _factory.CreateAgencyUserClientAsync(AgencyRole.Member, owner.User.AgencyId);
        using var other = await _factory.CreateAgencyUserClientAsync();

        Update(owner.Http, SettingKeys.FormMaxSubmissionsPerHour, "20");
        Update(owner.Http, SettingKeys.FormMaxSubmissionsPerHour, "20"); // unchanged: nothing recorded
        Update(owner.Http, SettingKeys.FormMaxSubmissionsPerHour, "25");
        Update(owner.Http, SettingKeys.FormMaxSubmissionsPerHour, null);
        (await owner.Http.PutAsync("/api/v1/settings/logo", Multipart("logo.png", PngBytes), Ct)).EnsureSuccessStatusCode();

        var history = await (await owner.Http.GetPathAsync("/api/v1/settings/audit")).ReadAsync<List<SettingAuditItem>>();
        using var byMember = await member.Http.GetPathAsync("/api/v1/settings/audit");
        var otherHistory = await (await other.Http.GetPathAsync("/api/v1/settings/audit")).ReadAsync<List<SettingAuditItem>>();

        // Newest first: logo, back to default, 20 → 25, none → 20.
        Assert.Equal(4, history.Count);
        Assert.Equal(("Logo", null, "yüklendi"), (history[0].Label, history[0].OldValue, history[0].NewValue));
        Assert.Equal((SettingKeys.FormMaxSubmissionsPerHour, "25", null), (history[1].Key, history[1].OldValue, history[1].NewValue));
        Assert.Equal(("20", "25"), (history[2].OldValue, history[2].NewValue));
        Assert.Equal((null, "20"), (history[3].OldValue, history[3].NewValue));
        Assert.All(history, h => Assert.False(string.IsNullOrEmpty(h.ChangedBy)));
        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);
        Assert.Empty(otherHistory);
    }

    private static void Update(HttpClient http, string key, string? value) =>
        http.PutJsonAsync("/api/v1/settings", new UpdateSettingsRequest(new Dictionary<string, string?> { [key] = value })).GetAwaiter().GetResult().EnsureSuccessStatusCode();

    private static async Task<FormResponse> CreateFormAsync(HttpClient http, bool withFile)
    {
        List<FormFieldDefinition> fields = [new("ad", "Ad", CustomFieldTypes.Text, true, null, null)];
        if (withFile)
        {
            fields.Add(new FormFieldDefinition("cv", "Özgeçmiş", CustomFieldTypes.File, false, null, null));
        }

        return await (await http.PostJsonAsync("/api/v1/forms", new FormRequest("Başvuru", null, fields, null, false, null, true))).ReadAsync<FormResponse>();
    }

    private static MultipartFormDataContent Multipart(string fileName, byte[] bytes)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent { { file, "file", fileName } };
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient http, string path, string fileName, byte[] bytes) =>
        await http.PostAsync(path, Multipart(fileName, bytes), Ct);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, string json) =>
        await http.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"), Ct);
}
