using AgencyHub.Infrastructure.NameResolution;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Infrastructure.Persistence.Interceptors;
using AgencyHub.Infrastructure.Tenancy;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgencyHub.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers tenant context and persistence interceptors shared by all modules.
    /// Hosts must also register an <c>ICurrentUser</c> implementation.
    /// </summary>
    public static IServiceCollection AddPersistenceCore(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<ITenantContextSetter>(sp => sp.GetRequiredService<TenantContext>());

        services.AddScoped<TenantSaveChangesInterceptor>();
        services.AddScoped<AuditableEntityInterceptor>();

        return services;
    }

    /// <summary>
    /// Registers the SSRF-safe outbound stack (address policy, connector, HTTP client, TLS probe).
    /// Hosts that call user-supplied URLs (the Worker) must use these and never a plain HttpClient.
    /// </summary>
    public static IServiceCollection AddOutboundAccess(this IServiceCollection services)
    {
        services.AddOptions<OutboundOptions>().BindConfiguration(OutboundOptions.SectionName);
        services.TryAddSingleton<IOutboundAddressPolicy, PublicInternetAddressPolicy>();
        services.TryAddSingleton<OutboundConnector>();
        services.TryAddSingleton<SafeHttpClient>();
        services.TryAddSingleton<TlsCertificateProbe>();
        services.AddOptions<TrustedApiOptions>().BindConfiguration(TrustedApiOptions.SectionName);
        services.TryAddSingleton<TrustedApiClient>();
        services.AddOptions<WebhookOptions>().BindConfiguration(WebhookOptions.SectionName);
        services.TryAddSingleton<WebhookClient>();
        services.AddOptions<DnsOptions>().BindConfiguration(DnsOptions.SectionName);
        services.TryAddSingleton<IDnsRecordResolver, DnsRecordResolver>();
        return services;
    }

    /// <summary>Server-disk storage for uploaded files (form attachments, agency logo). API host only.</summary>
    public static IServiceCollection AddFileStorage(this IServiceCollection services)
    {
        services.AddOptions<Files.FileStorageOptions>().BindConfiguration(Files.FileStorageOptions.SectionName);
        services.TryAddSingleton<Files.IFileStore, Files.DiskFileStore>();

        // Optional antivirus (ClamAV): with Storage:Antivirus:Host set, every form attachment is scanned before it is stored.
        services.AddOptions<Files.AntivirusOptions>().BindConfiguration(Files.AntivirusOptions.SectionName);
        services.TryAddSingleton<Files.IMalwareScanner>(sp =>
            string.IsNullOrWhiteSpace(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Files.AntivirusOptions>>().Value.Host)
                ? new Files.NoScanner()
                : new Files.ClamdScanner(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Files.AntivirusOptions>>()));
        return services;
    }

    /// <summary>Claude access for the AI advisor. Without Ai:AnthropicApiKey the generator reports "not configured".</summary>
    public static IServiceCollection AddAi(this IServiceCollection services)
    {
        services.AddOptions<Ai.AiOptions>().BindConfiguration(Ai.AiOptions.SectionName);
        services.TryAddSingleton<Ai.IAiTextGenerator, Ai.ClaudeTextGenerator>();
        return services;
    }

    public static IServiceCollection AddEmail(this IServiceCollection services)
    {
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.SectionName);
        services.TryAddSingleton<IEmailSender, SmtpEmailSender>();
        return services;
    }

    /// <summary>
    /// Attaches the shared interceptors to a module DbContext. Every module DbContext registration must call this.
    /// </summary>
    public static DbContextOptionsBuilder UsePersistenceInterceptors(
        this DbContextOptionsBuilder optionsBuilder,
        IServiceProvider serviceProvider)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        return optionsBuilder.AddInterceptors(
            serviceProvider.GetRequiredService<TenantSaveChangesInterceptor>(),
            serviceProvider.GetRequiredService<AuditableEntityInterceptor>());
    }
}
