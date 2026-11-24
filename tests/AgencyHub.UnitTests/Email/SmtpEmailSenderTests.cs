using AgencyHub.Infrastructure.Email;
using Microsoft.Extensions.Options;

namespace AgencyHub.UnitTests.Email;

public sealed class SmtpEmailSenderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "agencyhub-mail-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Writes_text_and_html_as_correctly_labelled_alternatives()
    {
        var sender = new SmtpEmailSender(Options.Create(new EmailOptions { PickupDirectory = _directory }));

        await sender.SendAsync(
            new EmailMessage(["alici@ornek.com"], "Konu", "<p>HTML gövde</p>", "Düz metin"),
            TestContext.Current.CancellationToken);

        var eml = await File.ReadAllTextAsync(Directory.GetFiles(_directory, "*.eml").Single(), TestContext.Current.CancellationToken);
        var plain = eml.IndexOf("Content-Type: text/plain", StringComparison.OrdinalIgnoreCase);
        var html = eml.IndexOf("Content-Type: text/html", StringComparison.OrdinalIgnoreCase);

        Assert.True(plain >= 0, "text/plain part missing");
        Assert.True(html > plain, "text/html part missing or not the preferred (last) alternative");
        Assert.Contains("multipart/alternative", eml, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException), true)] // unwritable pickup directory
    [InlineData(typeof(System.Net.Mail.SmtpException), true)]
    [InlineData(typeof(IOException), true)]
    [InlineData(typeof(InvalidOperationException), true)]
    [InlineData(typeof(ArgumentNullException), false)] // programming error: must surface
    [InlineData(typeof(OperationCanceledException), false)]
    public void Delivery_failures_are_classified(Type exceptionType, bool expected) =>
        Assert.Equal(expected, EmailFailure.IsDeliveryFailure((Exception)Activator.CreateInstance(exceptionType)!));

    [Fact]
    public async Task An_unwritable_pickup_directory_is_reported_as_a_delivery_failure()
    {
        // A file where the directory should be: creating the directory fails like an access-denied path.
        Directory.CreateDirectory(_directory);
        var blocker = Path.Combine(_directory, "blocked");
        await File.WriteAllTextAsync(blocker, "x", TestContext.Current.CancellationToken);
        var sender = new SmtpEmailSender(Options.Create(new EmailOptions { PickupDirectory = Path.Combine(blocker, "mail") }));

        var ex = await Record.ExceptionAsync(() =>
            sender.SendAsync(new EmailMessage(["alici@ornek.com"], "Konu", "<p>x</p>", "x"), TestContext.Current.CancellationToken));

        Assert.NotNull(ex);
        Assert.True(EmailFailure.IsDeliveryFailure(ex), ex.GetType().FullName);
    }
}
