using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Integrations.Contracts;
using AgencyHub.Modules.Integrations.Domain;
using AgencyHub.Modules.Integrations.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Integrations.Application;

/// <summary>Secret channel settings; serialized to JSON and encrypted before storage.</summary>
internal sealed record ChannelSettings(string? WebhookUrl, string? BotToken, string? ChatId);

internal sealed record ChannelRequest(string Name, ChannelKind Kind, AgencyNotificationKind Events, bool IsEnabled, string? WebhookUrl, string? BotToken, string? ChatId);

internal sealed record ChannelResponse(
    Guid Id,
    string Name,
    ChannelKind Kind,
    string Target,
    AgencyNotificationKind Events,
    bool IsEnabled,
    DateTimeOffset? LastSentAtUtc,
    string? LastError);

internal sealed record ChannelTestResult(bool Success, string? Error);

internal sealed partial class ChannelRequestValidator : AbstractValidator<ChannelRequest>
{
    public ChannelRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(NotificationChannel.NameMaxLength);
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Events).Must(e => e != AgencyNotificationKind.None && (e & ~(AgencyNotificationKind.SiteDown | AgencyNotificationKind.SiteRecovered | AgencyNotificationKind.CriticalFinding | AgencyNotificationKind.Report | AgencyNotificationKind.Automation)) == 0)
            .WithMessage("Select at least one valid event.");
        RuleFor(x => x.WebhookUrl).MaximumLength(1000);
        RuleFor(x => x.BotToken).Matches(BotTokenPattern()).When(x => !string.IsNullOrEmpty(x.BotToken))
            .WithMessage("The Telegram bot token format is invalid (123456789:ABC...).");
        RuleFor(x => x.ChatId).Matches(ChatIdPattern()).When(x => !string.IsNullOrEmpty(x.ChatId))
            .WithMessage("The chat id must be a number (e.g. -1001234567890) or @channelname.");
    }

    [GeneratedRegex(@"^\d{5,12}:[A-Za-z0-9_-]{30,50}$")]
    internal static partial Regex BotTokenPattern();

    [GeneratedRegex(@"^(-?\d{1,20}|@[A-Za-z0-9_]{5,32})$")]
    internal static partial Regex ChatIdPattern();
}

/// <summary>Encrypts channel secrets (Data Protection; key ring shared by API and Worker).</summary>
internal sealed class ChannelSecrets
{
    private readonly IDataProtector _protector;

    public ChannelSecrets(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector("AgencyHub.Integrations.Channel.v1");
    }

    public string Protect(ChannelSettings settings) => _protector.Protect(JsonSerializer.Serialize(settings));

    public ChannelSettings? Unprotect(string value)
    {
        try
        {
            return JsonSerializer.Deserialize<ChannelSettings>(_protector.Unprotect(value));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return null; // key ring lost: the channel must be re-entered
        }
    }
}

/// <summary>Builds provider payloads and posts them through the SSRF-safe <see cref="WebhookClient"/>.</summary>
internal sealed class ChannelDelivery
{
    private readonly WebhookClient _webhooks;

    public ChannelDelivery(WebhookClient webhooks)
    {
        _webhooks = webhooks;
    }

    /// <returns>Null on success, otherwise a user-facing error (never containing the secret URL).</returns>
    public async Task<string?> SendAsync(ChannelKind kind, ChannelSettings settings, AgencyNotification notification, CancellationToken cancellationToken)
    {
        var (uri, payload) = kind switch
        {
            ChannelKind.Teams => (new Uri(settings.WebhookUrl!), TeamsPayload(notification)),
            ChannelKind.Telegram => (new Uri($"https://api.telegram.org/bot{settings.BotToken}/sendMessage"), TelegramPayload(settings.ChatId!, notification)),
            _ => throw new InvalidOperationException("Unknown channel kind."),
        };

        var response = await _webhooks.PostJsonAsync(uri, payload, cancellationToken);
        if (response.StatusCode is >= 200 and < 300)
        {
            return null;
        }

        return response.StatusCode is { } status
            ? $"Kanal isteği reddetti (HTTP {status}). Adresi/anahtarı ve kanal izinlerini kontrol edin."
            : $"Kanala ulaşılamadı: {response.Error}";
    }

    /// <summary>Adaptive Card for Teams Workflows ("Post to a channel when a webhook request is received").</summary>
    internal static string TeamsPayload(AgencyNotification n)
    {
        var body = new JsonArray
        {
            new JsonObject { ["type"] = "TextBlock", ["text"] = n.Title, ["weight"] = "Bolder", ["size"] = "Medium", ["wrap"] = true },
            new JsonObject
            {
                ["type"] = "FactSet",
                ["facts"] = new JsonArray(n.Facts.Select(f => (JsonNode)new JsonObject { ["title"] = f.Label, ["value"] = f.Value }).ToArray()),
            },
        };
        var card = new JsonObject
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["body"] = body,
        };
        if (n.Link is not null)
        {
            card["actions"] = new JsonArray(new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = $"{ProductInfo.Name}'da aç", ["url"] = n.Link });
        }

        return new JsonObject
        {
            ["type"] = "message",
            ["attachments"] = new JsonArray(new JsonObject { ["contentType"] = "application/vnd.microsoft.card.adaptive", ["content"] = card }),
        }.ToJsonString();
    }

    /// <summary>Plain text (no parse_mode): site names and server texts cannot inject markup.</summary>
    internal static string TelegramPayload(string chatId, AgencyNotification n)
    {
        var lines = new List<string> { n.Title };
        lines.AddRange(n.Facts.Select(f => $"{f.Label}: {f.Value}"));
        if (n.Link is not null)
        {
            lines.Add(n.Link);
        }

        return new JsonObject
        {
            ["chat_id"] = chatId,
            ["text"] = string.Join('\n', lines),
            ["disable_web_page_preview"] = true,
        }.ToJsonString();
    }
}

/// <summary>Admin API for chat channels. Secrets are write-only: responses carry only a masked target.</summary>
internal sealed class ChannelService
{
    private readonly IntegrationsModuleDbContext _db;
    private readonly ChannelSecrets _secrets;
    private readonly ChannelDelivery _delivery;
    private readonly WebhookClient _webhooks;
    private readonly IValidator<ChannelRequest> _validator;
    private readonly TimeProvider _timeProvider;

    public ChannelService(IntegrationsModuleDbContext db, ChannelSecrets secrets, ChannelDelivery delivery, WebhookClient webhooks, IValidator<ChannelRequest> validator, TimeProvider timeProvider)
    {
        _db = db;
        _secrets = secrets;
        _delivery = delivery;
        _webhooks = webhooks;
        _validator = validator;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<ChannelResponse>> ListAsync(CancellationToken cancellationToken) =>
        (await _db.Channels.AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken)).Select(ToResponse).ToList();

    public async Task<ChannelResponse> CreateAsync(ChannelRequest request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);
        var (settings, target) = BuildSettings(request, existing: null);
        var channel = new NotificationChannel(request.Name, request.Kind, _secrets.Protect(settings), target, request.Events);
        if (!request.IsEnabled)
        {
            channel.Update(request.Name, request.Events, enabled: false);
        }

        _db.Channels.Add(channel);
        await _db.SaveChangesAsync(cancellationToken);
        return ToResponse(channel);
    }

    /// <summary>Secret fields left empty keep the stored values (the UI never receives them back).</summary>
    public async Task<ChannelResponse> UpdateAsync(Guid id, ChannelRequest request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);
        var channel = await FindAsync(id, cancellationToken);
        if (request.Kind != channel.Kind)
        {
            throw new BusinessRuleException("The channel type cannot be changed; create a new channel instead.");
        }

        channel.Update(request.Name, request.Events, request.IsEnabled);
        if (!string.IsNullOrWhiteSpace(request.WebhookUrl) || !string.IsNullOrWhiteSpace(request.BotToken) || !string.IsNullOrWhiteSpace(request.ChatId))
        {
            var (settings, target) = BuildSettings(request, _secrets.Unprotect(channel.SettingsProtected));
            channel.ReplaceSettings(_secrets.Protect(settings), target);
        }

        await _db.SaveChangesAsync(cancellationToken);
        return ToResponse(channel);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        _db.Channels.Remove(await FindAsync(id, cancellationToken));
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ChannelTestResult> TestAsync(Guid id, CancellationToken cancellationToken)
    {
        var channel = await FindAsync(id, cancellationToken);
        var settings = _secrets.Unprotect(channel.SettingsProtected);
        var error = settings is null
            ? "Kanal bilgileri çözülemedi; adresi/anahtarı yeniden girin."
            : await _delivery.SendAsync(channel.Kind, settings, new AgencyNotification(
                AgencyNotificationKind.None,
                $"{ProductInfo.Name} test bildirimi",
                [new NotificationFact("Kanal", channel.Name), new NotificationFact("Durum", "Bağlantı çalışıyor")]), cancellationToken);

        channel.RecordDelivery(_timeProvider.GetUtcNow(), error);
        await _db.SaveChangesAsync(cancellationToken);
        return new ChannelTestResult(error is null, error);
    }

    private (ChannelSettings Settings, string Target) BuildSettings(ChannelRequest request, ChannelSettings? existing)
    {
        switch (request.Kind)
        {
            case ChannelKind.Teams:
            {
                var url = string.IsNullOrWhiteSpace(request.WebhookUrl) ? existing?.WebhookUrl : request.WebhookUrl.Trim();
                if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !_webhooks.IsAllowed(uri) || uri.Host.EndsWith("telegram.org", StringComparison.OrdinalIgnoreCase))
                {
                    throw new BusinessRuleException("Enter a Microsoft Teams webhook URL (https://…webhook.office.com/… or a Workflows URL).");
                }

                return (new ChannelSettings(url, null, null), uri.Host);
            }

            case ChannelKind.Telegram:
            {
                var token = string.IsNullOrWhiteSpace(request.BotToken) ? existing?.BotToken : request.BotToken.Trim();
                var chat = string.IsNullOrWhiteSpace(request.ChatId) ? existing?.ChatId : request.ChatId.Trim();
                if (token is null || chat is null)
                {
                    throw new BusinessRuleException("Enter the Telegram bot token and chat id.");
                }

                // Only the bot id (before ':') is shown; the secret part never leaves the server.
                return (new ChannelSettings(null, token, chat), $"bot {token.Split(':')[0]} → {chat}");
            }

            default:
                throw new BusinessRuleException("Unknown channel type.");
        }
    }

    private async Task<NotificationChannel> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Channels.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new NotFoundException("Channel", id);

    private static ChannelResponse ToResponse(NotificationChannel c) =>
        new(c.Id, c.Name, c.Kind, c.Target, c.Events, c.IsEnabled, c.LastSentAtUtc, c.LastError);
}

/// <summary>Worker side: fans a notification out to the tenant's subscribed channels.</summary>
internal sealed partial class AgencyNotifier : IAgencyNotifier
{
    private readonly IntegrationsModuleDbContext _db;
    private readonly ChannelSecrets _secrets;
    private readonly ChannelDelivery _delivery;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AgencyNotifier> _logger;

    public AgencyNotifier(IntegrationsModuleDbContext db, ChannelSecrets secrets, ChannelDelivery delivery, TimeProvider timeProvider, ILogger<AgencyNotifier> logger)
    {
        _db = db;
        _secrets = secrets;
        _delivery = delivery;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task NotifyAsync(AgencyNotification notification, CancellationToken cancellationToken)
    {
        var channels = await _db.Channels.Where(c => c.IsEnabled).ToListAsync(cancellationToken);
        foreach (var channel in channels.Where(c => c.Wants(notification.Kind)))
        {
            var settings = _secrets.Unprotect(channel.SettingsProtected);
            string? error;
            try
            {
                error = settings is null
                    ? "Kanal bilgileri çözülemedi; adresi/anahtarı yeniden girin."
                    : await _delivery.SendAsync(channel.Kind, settings, notification, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = "Gönderim sırasında beklenmeyen hata.";
                LogDeliveryCrashed(_logger, ex, channel.Id);
            }

            channel.RecordDelivery(_timeProvider.GetUtcNow(), error);
            if (error is not null)
            {
                LogDeliveryFailed(_logger, channel.Id, error);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification to channel {ChannelId} failed: {Error}")]
    private static partial void LogDeliveryFailed(ILogger logger, Guid channelId, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notification to channel {ChannelId} crashed")]
    private static partial void LogDeliveryCrashed(ILogger logger, Exception exception, Guid channelId);
}
