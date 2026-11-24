using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using Microsoft.Extensions.Options;

namespace AgencyHub.Infrastructure.Email;

public sealed record EmailMessage(IReadOnlyCollection<string> To, string Subject, string HtmlBody, string TextBody);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

public static class EmailFailure
{
    /// <summary>
    /// Delivery failures a caller should log and survive (SMTP errors, unreachable server, unwritable pickup
    /// directory). Programming errors (null/argument exceptions) and cancellation are not included.
    /// </summary>
    public static bool IsDeliveryFailure(Exception exception) =>
        exception is SmtpException or IOException or InvalidOperationException or UnauthorizedAccessException;
}

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public string From { get; set; } = "Yaka Yazılım <no-reply@localhost>";

    /// <summary>SMTP server. When empty, messages are written as .eml files to <see cref="PickupDirectory"/> (development).</summary>
    public string? SmtpHost { get; set; }

    public int SmtpPort { get; set; } = 587;

    public bool EnableSsl { get; set; } = true;

    /// <summary>Production: provide via environment variables / secret store, never in appsettings.</summary>
    public string? UserName { get; set; }

    public string? Password { get; set; }

    public string PickupDirectory { get; set; } = "mail";
}

/// <summary>
/// Sends mail via SMTP, or drops .eml files into a pickup directory when no SMTP host is configured
/// (development: no real mail leaves the machine).
/// </summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private readonly IOptions<EmailOptions> _options;

    public SmtpEmailSender(IOptions<EmailOptions> options)
    {
        _options = options;
    }

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.To.Count == 0)
        {
            return;
        }

        var options = _options.Value;
        // Both bodies as explicit alternative views, least preferred first (RFC 2046): text, then HTML.
        // Setting Body together with AlternateViews makes .NET label the HTML part as text/plain.
        using var mail = new MailMessage { From = new MailAddress(options.From), Subject = message.Subject };
        mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.TextBody, System.Text.Encoding.UTF8, MediaTypeNames.Text.Plain));
        mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.HtmlBody, System.Text.Encoding.UTF8, MediaTypeNames.Text.Html));
        foreach (var recipient in message.To)
        {
            mail.To.Add(recipient);
        }

        using var client = new SmtpClient();
        if (string.IsNullOrWhiteSpace(options.SmtpHost))
        {
            // Relative paths are resolved against the application binaries, independent of the working directory.
            var directory = Path.GetFullPath(options.PickupDirectory, AppContext.BaseDirectory);
            Directory.CreateDirectory(directory);
            client.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            client.PickupDirectoryLocation = directory;
        }
        else
        {
            client.Host = options.SmtpHost;
            client.Port = options.SmtpPort;
            client.EnableSsl = options.EnableSsl;
            client.DeliveryMethod = SmtpDeliveryMethod.Network;
            if (!string.IsNullOrEmpty(options.UserName))
            {
                client.Credentials = new NetworkCredential(options.UserName, options.Password);
            }
        }

        await client.SendMailAsync(mail, cancellationToken);
    }
}
