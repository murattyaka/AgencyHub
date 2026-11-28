using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Automation.Application;

/// <summary>
/// Per-workflow webhook secrets (ADR-045): a trigger token external systems send to start the workflow, and a
/// separate signing key for outgoing calls. Both are random 256-bit values, encrypted with Data Protection (key ring
/// shared by API and Worker) and shown only to the agency's Owner/Admins.
/// </summary>
internal sealed class WorkflowSecrets
{
    private readonly IDataProtector _protector;

    public WorkflowSecrets(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector("AgencyHub.Automation.Webhook.v1");
    }

    public static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>Gives the workflow fresh secrets when it has none (or <paramref name="rotate"/> is set).</summary>
    public void Ensure(Workflow workflow, bool rotate = false)
    {
        if (rotate || workflow.TriggerTokenProtected is null || workflow.SigningSecretProtected is null)
        {
            workflow.SetWebhookSecrets(_protector.Protect(NewSecret()), _protector.Protect(NewSecret()));
        }
    }

    public string? Reveal(string? protectedValue)
    {
        if (protectedValue is null)
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(protectedValue);
        }
        catch (CryptographicException)
        {
            return null; // key ring lost: the admin rotates the secrets
        }
    }

    /// <summary>Constant-time comparison of a presented token with the stored one.</summary>
    public bool Matches(string? protectedValue, string? presented)
    {
        var expected = Reveal(protectedValue);
        if (expected is null || string.IsNullOrEmpty(presented) || presented.Length > 200)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(presented));
    }

    /// <summary>"sha256=" + hex HMAC of "{timestamp}.{body}" (Stripe-style; the timestamp limits replays).</summary>
    public static string Sign(string secret, string timestamp, string body)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}"));
        return "sha256=" + Convert.ToHexStringLower(mac);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>POSTs the run's visible data to an external HTTPS endpoint, signed with the workflow's key.</summary>
internal sealed class WebhookActionExecutor : IActionExecutor
{
    public const string SignatureHeader = "X-Yaka-Signature";
    public const string TimestampHeader = "X-Yaka-Timestamp";
    public const string DeliveryHeader = "X-Yaka-Delivery";

    private readonly AutomationModuleDbContext _db;
    private readonly WorkflowSecrets _secrets;
    private readonly WebhookClient _client;
    private readonly IOptions<AutomationOptions> _options;

    public WebhookActionExecutor(AutomationModuleDbContext db, WorkflowSecrets secrets, WebhookClient client, IOptions<AutomationOptions> options)
    {
        _db = db;
        _secrets = secrets;
        _client = client;
        _options = options;
    }

    /// <summary>
    /// Worth another try: the other side may be briefly down or busy (no connection, timeout, 408, 429, 5xx). Never retried:
    /// refused addresses (SSRF policy, DNS) and answers that will not change (other 4xx).
    /// </summary>
    internal static bool IsTransient(int? statusCode, string? error) => statusCode is null
        ? error is not ("Webhook address is not allowed." or "The webhook host resolves to a blocked address." or "The webhook host could not be resolved.")
        : statusCode is 408 or 429 or >= 500;

    /// <summary>Wait before attempt <paramref name="nextAttempt"/> (2, 3, …): base delay times the attempt number.</summary>
    internal static TimeSpan RetryDelay(int baseSeconds, int nextAttempt) => TimeSpan.FromSeconds(Math.Max(0, baseSeconds) * Math.Max(1, nextAttempt - 1));

    public string Type => AutomationCatalog.WebhookAction;

    public async Task<string> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        var url = context.Raw("url");
        if (!WebhookAddress.IsValid(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new ActionFailedException("Webhook adresi geçersiz.");
        }

        var workflowId = context.WorkflowId;
        var protectedSecret = await _db.Workflows.AsNoTracking().Where(w => w.Id == workflowId).Select(w => w.SigningSecretProtected).SingleOrDefaultAsync(cancellationToken);
        var secret = _secrets.Reveal(protectedSecret)
            ?? throw new ActionFailedException("Akışın imza anahtarı okunamadı; akış ayarlarındaki Webhook bölümünden anahtarları yenileyin.");

        var data = context.Fields.Where(f => !f.Hidden && context.Data.TryGetValue(f.Key, out var v) && !string.IsNullOrWhiteSpace(v))
            .ToDictionary(f => f.Key, f => context.Data[f.Key]);
        var message = context.Text("message", 2000);
        var body = JsonSerializer.Serialize(new
        {
            workflow = context.WorkflowName,
            workflowId = context.WorkflowId,
            runId = context.RunId,
            trigger = context.Trigger,
            sentAtUtc = context.Now,
            message = message.Length == 0 ? null : message,
            data,
        }, AutomationJson.Options);

        var timestamp = context.Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var headers = new Dictionary<string, string>
        {
            [TimestampHeader] = timestamp,
            [SignatureHeader] = WorkflowSecrets.Sign(secret, timestamp, body),
            [DeliveryHeader] = $"{context.RunId:N}-{context.Index.ToString(CultureInfo.InvariantCulture)}",
        };

        // Same delivery id on every attempt, so the receiver can recognise a repeat (idempotency on their side).
        var maxAttempts = Math.Clamp(_options.Value.WebhookMaxAttempts, 1, 5);
        TrustedApiResponse response;
        var attempt = 1;
        while (true)
        {
            response = await _client.PostJsonToPublicHostAsync(uri, body, headers, cancellationToken);
            if (attempt >= maxAttempts || !IsTransient(response.StatusCode, response.Error) || response.StatusCode is >= 200 and < 300)
            {
                break;
            }

            attempt++;
            await Task.Delay(RetryDelay(_options.Value.WebhookRetryDelaySeconds, attempt), cancellationToken);
        }

        var tries = attempt > 1 ? $" ({attempt.ToString(CultureInfo.InvariantCulture)}. denemede)" : string.Empty;
        if (response.StatusCode is null)
        {
            throw new ActionFailedException(response.Error switch
            {
                "The webhook host resolves to a blocked address." => "Webhook adresi yerel ya da özel bir ağa çıkıyor; yalnızca internet adreslerine gönderilebilir.",
                "The webhook host could not be resolved." => "Webhook adresi bulunamadı (DNS).",
                "The webhook did not answer in time." => "Karşı sistem zamanında yanıt vermedi.",
                "TLS error while connecting to the webhook." => "Karşı sistemle güvenli (TLS) bağlantı kurulamadı.",
                _ => "Karşı sisteme ulaşılamadı.",
            });
        }

        if (response.StatusCode is < 200 or >= 300)
        {
            throw new ActionFailedException($"Karşı sistem HTTP {response.StatusCode.Value.ToString(CultureInfo.InvariantCulture)} yanıtı verdi{tries}.");
        }

        return $"Gönderildi (HTTP {response.StatusCode.Value.ToString(CultureInfo.InvariantCulture)}{(attempt > 1 ? $", {attempt.ToString(CultureInfo.InvariantCulture)}. denemede" : string.Empty)}).";
    }
}

internal enum WebhookIngressResult
{
    Accepted = 1,
    NotFound = 2,
    Inactive = 3,
    Invalid = 4,
}

/// <summary>
/// Inbound webhook trigger. The caller is anonymous at the HTTP level: the workflow id in the route selects a
/// workflow across tenants and the token header proves the caller may start it; only then is the tenant set
/// (like an API key, never from the route alone). Only declared fields are kept, as plain text.
/// </summary>
internal sealed partial class WebhookIngress
{
    public const int MaxBodyBytes = 16 * 1024;
    private const int MaxValueLength = 500;

    private readonly AutomationModuleDbContext _db;
    private readonly WorkflowSecrets _secrets;
    private readonly ITenantContextSetter _tenant;
    private readonly TimeProvider _timeProvider;

    public WebhookIngress(AutomationModuleDbContext db, WorkflowSecrets secrets, ITenantContextSetter tenant, TimeProvider timeProvider)
    {
        _db = db;
        _secrets = secrets;
        _tenant = tenant;
        _timeProvider = timeProvider;
    }

    public async Task<(WebhookIngressResult Result, Guid? EventId)> AcceptAsync(Guid workflowId, string? token, byte[] body, string? idempotencyKey, CancellationToken ct)
    {
        // SECURITY REVIEWED: cross-tenant lookup by id only to verify the token; nothing is returned before the token matches.
        var workflow = await _db.Workflows.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName]).AsNoTracking()
            .Where(w => w.Id == workflowId)
            .Select(w => new { w.AgencyId, w.IsEnabled, w.TriggerKind, w.PublishedVersion, w.TriggerTokenProtected })
            .SingleOrDefaultAsync(ct);
        if (workflow is null || !_secrets.Matches(workflow.TriggerTokenProtected, token))
        {
            return (WebhookIngressResult.NotFound, null);
        }

        if (!workflow.IsEnabled || workflow.TriggerKind != TriggerKind.Webhook)
        {
            return (WebhookIngressResult.Inactive, null);
        }

        _tenant.SetTenant(workflow.AgencyId);
        var version = workflow.PublishedVersion;
        var json = await _db.Versions.AsNoTracking().Where(v => v.WorkflowId == workflowId && v.Version == version).Select(v => v.DefinitionJson).SingleAsync(ct);
        var fields = AutomationCatalog.FieldsFor(AutomationJson.Deserialize<WorkflowDefinition>(json).Trigger)
            .Where(f => AutomationCatalog.CommonFields.All(c => c.Key != f.Key)).ToList();

        if (!TryReadFields(body, fields, out var data))
        {
            return (WebhookIngressResult.Invalid, null);
        }

        var key = !string.IsNullOrWhiteSpace(idempotencyKey) && IdempotencyKeyPattern().IsMatch(idempotencyKey)
            ? $"hook:{workflowId:N}:{idempotencyKey}"
            : $"hook:{Guid.NewGuid():N}";
        var existing = await _db.Events.Where(e => e.Type == InboxEvent.WebhookType && e.SourceKey == key).Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct);
        if (existing is { } id)
        {
            return (WebhookIngressResult.Accepted, id); // same Idempotency-Key: already queued
        }

        var inbox = new InboxEvent(InboxEvent.WebhookType, key, AutomationEventPublisher.SerializeData(data), _timeProvider.GetUtcNow(), workflowId);
        _db.Events.Add(inbox);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            throw new ConflictException("The same Idempotency-Key is being processed.");
        }

        return (WebhookIngressResult.Accepted, inbox.Id);
    }

    internal static bool TryReadFields(byte[] body, IReadOnlyList<TriggerField> fields, out Dictionary<string, string?> data)
    {
        data = [];
        if (body.Length == 0)
        {
            return true; // a bare "start" call
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var field in fields)
            {
                if (!TryGetProperty(document.RootElement, field.Key, out var value))
                {
                    continue;
                }

                var text = value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.Number => value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(text))
                {
                    text = text.Trim();
                    data[field.Key] = text.Length <= MaxValueLength ? text : text[..MaxValueLength];
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetProperty(JsonElement root, string key, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdempotencyKeyPattern();
}
