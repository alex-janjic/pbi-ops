using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace PbiOps.Server.Alerts;

/// <summary>How the server sends mail, from its configuration: Email__Smtp__Host, __Port, __Username, __Password, __From and __Security.</summary>
/// <param name="Security">"StartTls" (the default), "Ssl" or "None".</param>
public sealed record SmtpOptions(string? Host, int Port, string? Username, string? Password, string? From, string Security)
{
    public bool Configured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);

    public override string ToString() => $"SmtpOptions {{ Host = {Host}, Port = {Port}, From = {From}, Password = *** }}";
}

public sealed record EmailMessage(IReadOnlyList<string> To, string Subject, string Body);

/// <summary>Sends a message, or says why it could not. The mail server is set in the server's configuration and nowhere else.</summary>
public interface IEmailSender
{
    /// <summary>False when no mail server is configured, so nothing can be sent.</summary>
    bool Configured { get; }

    /// <exception cref="EmailFailedException">It was not sent. The message is a sentence for the operator.</exception>
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

public sealed class EmailFailedException(string message) : Exception(message);

/// <summary>
/// Hands messages to an SMTP server. Apart from the Power BI pipeline and the
/// webhook sender, this is the only thing in the product that opens a network
/// connection, and it only ever connects to the one mail server the
/// administrator configured.
/// </summary>
internal sealed class SmtpEmailSender(SmtpOptions options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public bool Configured => options.Configured;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (!options.Configured) throw new EmailFailedException("No mail server is configured. Set Email__Smtp__Host and Email__Smtp__From on the server.");

        var mail = new MimeMessage();
        mail.From.Add(MailboxAddress.Parse(options.From!));
        // Each recipient gets it without seeing who else did.
        foreach (var address in message.To) mail.Bcc.Add(MailboxAddress.Parse(address));
        mail.Subject = message.Subject;

        mail.Body = new BodyBuilder { TextBody = message.Body }.ToMessageBody();

        try
        {
            using var client = new SmtpClient { Timeout = 30_000 };
            var security = options.Security.ToLowerInvariant() switch
            {
                "ssl" => SecureSocketOptions.SslOnConnect,
                "none" => SecureSocketOptions.None,
                _ => SecureSocketOptions.StartTls,
            };
            await client.ConnectAsync(options.Host!, options.Port, security, cancellationToken);
            if (!string.IsNullOrEmpty(options.Username)) await client.AuthenticateAsync(options.Username, options.Password ?? "", cancellationToken);
            await client.SendAsync(new MailKit.SendRequest(mail), cancellationToken);
            await client.DisconnectAsync(quit: true, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // What a mail server says can hold addresses and host names; it goes to the log, not to the screen.
            logger.LogWarning(exception, "The mail server did not take a message.");
            throw new EmailFailedException(exception switch
            {
                AuthenticationException => "The mail server refused the user name and password it was given.",
                SmtpCommandException => "The mail server refused the message.",
                _ => "The mail server could not be reached.",
            });
        }
    }
}
