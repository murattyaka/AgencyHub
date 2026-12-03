using AgencyHub.Infrastructure.Files;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Customization.Application;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Customization.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgencyHub.Modules.Customization;

/// <summary>
/// Kodsuz özelleştirme (ADR-046): custom fields on clients, projects and tasks; public forms; saved list views.
/// API: <see cref="AddCustomizationModule"/> (needs the Client, Project, Identity contracts; Work and CRM optional).
/// Worker: <see cref="AddCustomizationReaders"/> (Akış Stüdyosu reads custom values and forms).
/// </summary>
public static class CustomizationModule
{
    /// <summary>Rate limit policy of the anonymous public form endpoints (registered by the API host).</summary>
    public const string PublicFormRateLimitPolicy = "public-forms";

    public static IServiceCollection AddCustomizationModule(this IServiceCollection services)
    {
        AddCustomizationReaders(services);
        services.AddOptions<CustomizationOptions>().BindConfiguration(CustomizationOptions.SectionName);
        services.AddScoped<CustomFieldService>();
        services.AddScoped<FormService>();
        services.AddScoped<PublicFormService>();
        services.AddOptions<CaptchaOptions>().BindConfiguration(CaptchaOptions.SectionName);
        services.AddScoped<ICaptchaVerifier, RecaptchaVerifier>();
        services.AddScoped<SavedViewService>();
        services.AddValidatorsFromAssemblyContaining<FormService>(includeInternalTypes: true);
        return services;
    }

    public static IServiceCollection AddCustomizationReaders(this IServiceCollection services)
    {
        services.AddModuleDbContext<CustomizationModuleDbContext>(CustomizationModuleDbContext.Schema);
        services.AddScoped<ICustomFieldReader, CustomFieldReader>();
        services.AddScoped<ICustomFieldFinder, CustomFieldFinder>();
        services.AddScoped<ICustomValueCleaner, CustomValueCleaner>();
        services.AddScoped<IFormDirectory, FormDirectory>();
        return services;
    }

    public static IEndpointRouteBuilder MapCustomizationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Definitions: everyone reads (pages render the fields), Owner/Admin change them.
        var fields = endpoints.MapGroup("/api/v1/custom-fields").WithTags("Customization").RequireAuthorization(AuthorizationPolicies.AgencyMember);
        fields.MapGet("/", ([AsParameters] FieldListQuery q, CustomFieldService s, CancellationToken ct) => s.ListAsync(q, ct)).WithName("ListCustomFields");
        fields.MapPost("/", CreateFieldAsync).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("CreateCustomField");
        fields.MapPut("/{id:guid}", (Guid id, FieldDefinitionRequest r, CustomFieldService s, CancellationToken ct) => s.UpdateAsync(id, r, ct))
            .RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("UpdateCustomField");
        fields.MapDelete("/{id:guid}", DeleteFieldAsync).RequireAuthorization(AuthorizationPolicies.AgencyAdmin).WithName("DeleteCustomField");

        // Values: viewers read, editors (Owner/Admin/Member) write.
        fields.MapGet("/values/{entityType}/{entityId:guid}", (string entityType, Guid entityId, CustomFieldService s, CancellationToken ct) => s.GetValuesAsync(entityType, entityId, ct))
            .WithName("GetCustomFieldValues");
        // One field of many records at once (list columns): ids = comma separated, at most 100.
        fields.MapGet("/values/{entityType}", (string entityType, string key, string ids, CustomFieldService s, CancellationToken ct) => s.ColumnAsync(entityType, key, ids, ct))
            .WithName("GetCustomFieldColumn");
        fields.MapPut("/values/{entityType}/{entityId:guid}", (string entityType, Guid entityId, ValuesRequest r, CustomFieldService s, CancellationToken ct) => s.SetValuesAsync(entityType, entityId, r, ct))
            .RequireAuthorization(AuthorizationPolicies.AgencyEditor).WithName("SetCustomFieldValues");

        var forms = endpoints.MapGroup("/api/v1/forms").WithTags("Forms").RequireAuthorization(AuthorizationPolicies.AgencyAdmin);
        forms.MapGet("/", (FormService s, CancellationToken ct) => s.ListAsync(ct)).WithName("ListForms");
        forms.MapGet("/{id:guid}", (Guid id, FormService s, CancellationToken ct) => s.GetAsync(id, ct)).WithName("GetForm");
        forms.MapPost("/", CreateFormAsync).WithName("CreateForm");
        forms.MapPut("/{id:guid}", (Guid id, FormRequest r, FormService s, CancellationToken ct) => s.UpdateAsync(id, r, ct)).WithName("UpdateForm");
        forms.MapPost("/{id:guid}/rotate-link", (Guid id, FormService s, CancellationToken ct) => s.RotateLinkAsync(id, ct)).WithName("RotateFormLink");
        forms.MapDelete("/{id:guid}", DeleteFormAsync).WithName("DeleteForm");
        forms.MapGet("/{id:guid}/submissions", SubmissionsAsync).WithName("ListFormSubmissions");
        forms.MapGet("/{id:guid}/submissions/{submissionId:guid}/files/{fileId:guid}", DownloadSubmissionFileAsync).WithName("DownloadFormSubmissionFile");

        var views = endpoints.MapGroup("/api/v1/saved-views").WithTags("Customization").RequireAuthorization(AuthorizationPolicies.AgencyMember);
        views.MapGet("/", ([AsParameters] SavedViewQuery q, SavedViewService s, CancellationToken ct) => s.ListAsync(q, ct)).WithName("ListSavedViews");
        views.MapPost("/", CreateViewAsync).WithName("CreateSavedView");
        views.MapDelete("/{id:guid}", DeleteViewAsync).WithName("DeleteSavedView");

        // Public forms (anonymous; capability URL token, rate limited, small bodies).
        var publicForms = endpoints.MapGroup("/api/v1/public/forms").WithTags("Forms").AllowAnonymous().RequireRateLimiting(PublicFormRateLimitPolicy);
        publicForms.MapGet("/{token}", GetPublicFormAsync).WithName("GetPublicForm");
        publicForms.MapPost("/{token}", SubmitPublicFormAsync).WithName("SubmitPublicForm").DisableAntiforgery();
        publicForms.MapPost("/{token}/files", UploadPublicFileAsync).WithName("UploadPublicFormFile").DisableAntiforgery();
        publicForms.MapGet("/{token}/logo", GetPublicLogoAsync).WithName("GetPublicFormLogo");
        return endpoints;
    }

    /// <summary>An attachment of a stored answer. Always a download (never rendered in the panel's origin).</summary>
    private static async Task<IResult> DownloadSubmissionFileAsync(Guid id, Guid submissionId, Guid fileId, FormService s, CancellationToken ct)
    {
        if (await s.OpenFileAsync(id, submissionId, fileId, ct) is not { } file)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.File(file.Content, file.Info.ContentType, file.Info.Name, enableRangeProcessing: false);
    }

    private static async Task<IResult> UploadPublicFileAsync(string token, HttpRequest request, PublicFormService s, CancellationToken ct)
    {
        // Room for the multipart envelope around a 5 MB file; anything bigger is cut off while reading.
        const long envelope = 64 * 1024;
        if (request.ContentLength > PublicFormService.MaxFileBytes + envelope || !request.HasFormContentType)
        {
            return TypedResults.StatusCode(request.HasFormContentType ? StatusCodes.Status413PayloadTooLarge : StatusCodes.Status415UnsupportedMediaType);
        }

        if (request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = PublicFormService.MaxFileBytes + envelope;
        }

        IFormFile? file;
        try
        {
            var files = (await request.ReadFormAsync(ct)).Files;
            file = files.Count > 0 ? files[0] : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or Microsoft.AspNetCore.Http.BadHttpRequestException)
        {
            return TypedResults.Problem("The upload could not be read.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (file is null || file.Length is 0 or > PublicFormService.MaxFileBytes)
        {
            return TypedResults.Problem("Dosya boş ya da 5 MB'tan büyük.", statusCode: StatusCodes.Status400BadRequest);
        }

        await using var stream = file.OpenReadStream();
        var (status, result) = await s.UploadAsync(token, stream, file.FileName, ct);
        return status switch
        {
            PublicUploadStatus.Accepted => TypedResults.Ok(result),
            PublicUploadStatus.TooMany => TypedResults.Problem("Şu anda çok fazla dosya yükleniyor; lütfen biraz sonra tekrar deneyin.", statusCode: StatusCodes.Status429TooManyRequests),
            PublicUploadStatus.Infected => TypedResults.Problem("Dosya güvenlik taramasından geçemedi; başka bir dosya seçin.", statusCode: StatusCodes.Status400BadRequest),
            PublicUploadStatus.ScannerUnavailable => TypedResults.Problem("Güvenlik taraması şu anda yapılamıyor; lütfen biraz sonra tekrar deneyin.", statusCode: StatusCodes.Status503ServiceUnavailable),
            PublicUploadStatus.Invalid =>TypedResults.Problem("Yalnızca PDF, PNG, JPG, DOCX ve XLSX dosyaları kabul edilir (en fazla 5 MB).", statusCode: StatusCodes.Status400BadRequest),
            _ => TypedResults.NotFound(),
        };
    }

    private static async Task<IResult> GetPublicLogoAsync(string token, PublicFormService s, HttpContext http, CancellationToken ct)
    {
        if (await s.LogoAsync(token, ct) is not { } logo)
        {
            return TypedResults.NotFound();
        }

        http.Response.Headers.CacheControl = "public, max-age=300";
        return TypedResults.File(logo.Content, logo.Info.ContentType);
    }

    private static async Task<Created<FieldDefinitionResponse>> CreateFieldAsync(FieldDefinitionRequest r, CustomFieldService s, CancellationToken ct)
    {
        var created = await s.CreateAsync(r, ct);
        return TypedResults.Created($"/api/v1/custom-fields/{created.Id}", created);
    }

    private static async Task<NoContent> DeleteFieldAsync(Guid id, CustomFieldService s, CancellationToken ct)
    {
        await s.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Created<FormResponse>> CreateFormAsync(FormRequest r, FormService s, CancellationToken ct)
    {
        var created = await s.CreateAsync(r, ct);
        return TypedResults.Created($"/api/v1/forms/{created.Id}", created);
    }

    private static async Task<NoContent> DeleteFormAsync(Guid id, FormService s, CancellationToken ct)
    {
        await s.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<PagedResult<SubmissionResponse>>> SubmissionsAsync(Guid id, [AsParameters] SubmissionQuery q, FormService s, CancellationToken ct) =>
        TypedResults.Ok(await s.SubmissionsAsync(id, q, ct));

    private static async Task<Created<SavedViewResponse>> CreateViewAsync(SavedViewRequest r, SavedViewService s, CancellationToken ct)
    {
        var created = await s.CreateAsync(r, ct);
        return TypedResults.Created($"/api/v1/saved-views/{created.Id}", created);
    }

    private static async Task<NoContent> DeleteViewAsync(Guid id, SavedViewService s, CancellationToken ct)
    {
        await s.DeleteAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> GetPublicFormAsync(string token, PublicFormService s, CancellationToken ct) =>
        await s.GetAsync(token, ct) is { } form ? TypedResults.Ok(form) : TypedResults.NotFound();

    private static async Task<IResult> SubmitPublicFormAsync(string token, HttpRequest request, PublicFormService s, CancellationToken ct)
    {
        if (request.ContentLength > PublicFormService.MaxBodyBytes)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        // Chunked bodies have no Content-Length: cap what the server will read at all.
        if (request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = PublicFormService.MaxBodyBytes;
        }

        PublicSubmitRequest? body;
        try
        {
            body = await request.ReadFromJsonAsync<PublicSubmitRequest>(CustomizationJson.Options, ct);
        }
        catch (System.Text.Json.JsonException)
        {
            return TypedResults.Problem("The body must be a JSON object.", statusCode: StatusCodes.Status400BadRequest);
        }

        var (status, message) = await s.SubmitAsync(token, body ?? new PublicSubmitRequest(null, null), request.HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        return status switch
        {
            PublicSubmitStatus.Accepted => TypedResults.Ok(new PublicSubmitResponse(message!)),
            PublicSubmitStatus.TooMany => TypedResults.Problem("Bu form şu anda çok fazla başvuru alıyor; lütfen biraz sonra tekrar deneyin.", statusCode: StatusCodes.Status429TooManyRequests),
            PublicSubmitStatus.CaptchaFailed => TypedResults.Problem("Lütfen \"Ben robot değilim\" doğrulamasını tamamlayın.", statusCode: StatusCodes.Status400BadRequest),
            PublicSubmitStatus.CaptchaUnavailable => TypedResults.Problem("Doğrulama servisine şu anda ulaşılamıyor; lütfen biraz sonra tekrar deneyin.", statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => TypedResults.NotFound(),
        };
    }
}
