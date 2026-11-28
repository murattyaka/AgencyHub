using AgencyHub.Modules.Automation.Application;

namespace AgencyHub.UnitTests.Automation;

/// <summary>Giden webhook yeniden denemesi: only temporary failures are retried, with growing waits.</summary>
public sealed class WebhookRetryTests
{
    [Theory]
    [InlineData(500, true)]
    [InlineData(502, true)]
    [InlineData(503, true)]
    [InlineData(429, true)]
    [InlineData(408, true)]
    [InlineData(400, false)]
    [InlineData(401, false)]
    [InlineData(404, false)]
    [InlineData(410, false)]
    [InlineData(200, false)]
    [InlineData(301, false)]
    public void Http_answers_are_retried_only_when_the_other_side_may_recover(int status, bool retry)
    {
        Assert.Equal(retry, WebhookActionExecutor.IsTransient(status, null));
    }

    [Theory]
    [InlineData("The webhook could not be reached.", true)]
    [InlineData("The webhook did not answer in time.", true)]
    [InlineData("TLS error while connecting to the webhook.", true)]
    [InlineData("The webhook host resolves to a blocked address.", false)] // SSRF policy: never again
    [InlineData("The webhook host could not be resolved.", false)]
    [InlineData("Webhook address is not allowed.", false)]
    public void Transport_failures_are_retried_except_refused_addresses(string error, bool retry)
    {
        Assert.Equal(retry, WebhookActionExecutor.IsTransient(null, error));
    }

    [Fact]
    public void Waits_grow_with_the_attempt_and_never_go_negative()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), WebhookActionExecutor.RetryDelay(2, 2));
        Assert.Equal(TimeSpan.FromSeconds(4), WebhookActionExecutor.RetryDelay(2, 3));
        Assert.Equal(TimeSpan.FromSeconds(8), WebhookActionExecutor.RetryDelay(2, 5));
        Assert.Equal(TimeSpan.Zero, WebhookActionExecutor.RetryDelay(0, 3));
        Assert.Equal(TimeSpan.Zero, WebhookActionExecutor.RetryDelay(-5, 3));
    }
}
