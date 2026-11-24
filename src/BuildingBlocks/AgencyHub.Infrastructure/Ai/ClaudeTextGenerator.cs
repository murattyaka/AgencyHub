using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.Ai;

public sealed class AiOptions
{
    public const string SectionName = "Ai";

    /// <summary>Anthropic API key. Secret: environment variable Ai__AnthropicApiKey or user-secrets only.</summary>
    public string? AnthropicApiKey { get; set; }

    public string Model { get; set; } = "claude-opus-5-5";

    public int MaxTokens { get; set; } = 16000;
}

/// <param name="System">Instructions (role, rules, output language).</param>
/// <param name="Prompt">The data to analyse.</param>
/// <param name="JsonSchema">JSON Schema the answer must follow (structured outputs).</param>
public sealed record AiRequest(string System, string Prompt, IReadOnlyDictionary<string, JsonElement> JsonSchema);

public sealed record AiResult(bool Success, string? Json, string? Error, string? Model, long InputTokens, long OutputTokens);

/// <summary>Language-model access for modules (they never reference the SDK or HTTP directly).</summary>
public interface IAiTextGenerator
{
    /// <summary>False when no API key is configured: callers use their rule-based fallback.</summary>
    bool IsConfigured { get; }

    Task<AiResult> GenerateJsonAsync(AiRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Claude (Anthropic Messages API) with adaptive thinking, structured JSON output and server-side refusal
/// fallback. Only what the caller puts in the prompt leaves the platform; errors are returned, never thrown.
/// </summary>
public sealed class ClaudeTextGenerator : IAiTextGenerator, IDisposable
{
    private readonly IOptions<AiOptions> _options;
    private readonly Lazy<AnthropicClient> _client;

    public ClaudeTextGenerator(IOptions<AiOptions> options)
    {
        _options = options;
        _client = new Lazy<AnthropicClient>(() => new AnthropicClient { ApiKey = options.Value.AnthropicApiKey });
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.Value.AnthropicApiKey);

    public async Task<AiResult> GenerateJsonAsync(AiRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsConfigured)
        {
            return new AiResult(false, null, "AI is not configured.", null, 0, 0);
        }

        var options = _options.Value;
        try
        {
            var response = await _client.Value.Beta.Messages.Create(
                new MessageCreateParams
                {
                    Model = options.Model,
                    MaxTokens = options.MaxTokens,
                    Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                    Fallbacks = new Default(),
                    Thinking = new BetaThinkingConfigAdaptive(),
                    OutputConfig = new BetaOutputConfig
                    {
                        Effort = Effort.High,
                        Format = new BetaJsonOutputFormat { Schema = request.JsonSchema.ToDictionary() },
                    },
                    System = request.System,
                    Messages = [new BetaUserMessageParam { Content = request.Prompt }],
                },
                cancellationToken: cancellationToken);

            var usage = (response.Usage.InputTokens, response.Usage.OutputTokens);
            if (response.StopReason == "refusal")
            {
                return new AiResult(false, null, "The model declined this request.", response.Model, usage.InputTokens, usage.OutputTokens);
            }

            if (response.StopReason == "max_tokens")
            {
                return new AiResult(false, null, "The answer was cut off (max_tokens).", response.Model, usage.InputTokens, usage.OutputTokens);
            }

            var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
            return new AiResult(true, text, null, response.Model, usage.InputTokens, usage.OutputTokens);
        }
        catch (AnthropicUnauthorizedException)
        {
            return new AiResult(false, null, "The Anthropic API key was rejected.", options.Model, 0, 0);
        }
        catch (AnthropicRateLimitException)
        {
            return new AiResult(false, null, "Anthropic rate limit reached; try again later.", options.Model, 0, 0);
        }
        catch (Anthropic5xxException)
        {
            return new AiResult(false, null, "Anthropic service error; try again later.", options.Model, 0, 0);
        }
        catch (AnthropicApiException ex)
        {
            return new AiResult(false, null, $"Anthropic API error: {ex.Message}", options.Model, 0, 0);
        }
        catch (AnthropicIOException)
        {
            return new AiResult(false, null, "Anthropic API could not be reached.", options.Model, 0, 0);
        }
    }

    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }
}
