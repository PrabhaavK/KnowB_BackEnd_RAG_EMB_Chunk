using KnowledgeBase.Application.Abstractions.Operations;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace KnowledgeBase.Infrastructure.Operations;

/// <summary>Email settings (section "Email"). Provider "Dev" writes files; "Smtp" sends real mail.</summary>
public sealed class EmailOptions
{
    public string Provider { get; set; } = "Dev";
    public string Host { get; set; } = "smtp.gmail.com";
    public int Port { get; set; } = 587;
    /// <summary>true = STARTTLS on 587/2525 (or implicit TLS on 465); false = no encryption (local test servers only).</summary>
    public bool EnableSsl { get; set; } = true;
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "KnowledgeHub AI";
    public int TimeoutSeconds { get; set; } = 20;
}

/// <summary>
/// Real email over SMTP (Brevo, Gmail app password, Office 365, ...) using MailKit.
/// MailKit always authenticates explicitly (AUTH PLAIN/LOGIN after STARTTLS); System.Net.Mail.SmtpClient
/// can silently skip AUTH, which Brevo rejects with "5.7.0 Please authenticate first".
/// Email is best-effort: failures are logged with the server's exact reply but never fail the business
/// operation (registration, approval, access requests). Users can always use "resend confirmation".
/// </summary>
public sealed class SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
    {
        var o = options.Value;
        var from = string.IsNullOrWhiteSpace(o.FromAddress) ? o.UserName : o.FromAddress;

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(o.FromName, from));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = new BodyBuilder { HtmlBody = htmlBody }.ToMessageBody();

        var security = !o.EnableSsl ? SecureSocketOptions.None
            : o.Port == 465 ? SecureSocketOptions.SslOnConnect
            : SecureSocketOptions.StartTls;

        logger.LogInformation("SMTP → {Host}:{Port} security={Security} user={User} from={From} to={Recipient} subject='{Subject}'",
            o.Host, o.Port, security, o.UserName, from, to, subject);
        var started = System.Diagnostics.Stopwatch.StartNew();

        using var client = new SmtpClient { Timeout = Math.Max(5, o.TimeoutSeconds) * 1000 };
        try
        {
            await client.ConnectAsync(o.Host, o.Port, security, ct);
            if (!string.IsNullOrEmpty(o.UserName))
                await client.AuthenticateAsync(o.UserName, o.Password, ct);
            var reply = await client.SendAsync(message, ct);
            await client.DisconnectAsync(true, ct);
            logger.LogInformation("SMTP ← accepted by {Host} in {Ms} ms: {Reply} ('{Subject}' to {Recipient}). Check Brevo → Transactional → Logs for delivery.",
                o.Host, started.ElapsedMilliseconds, reply, subject, to);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (AuthenticationException ex)
        {
            logger.LogError(ex, "SMTP ← LOGIN FAILED after {Ms} ms at {Host}:{Port} for user {User}: {Reason}. " +
                "Email:UserName must be the SMTP login and Email:Password the SMTP key (Brevo: xsmtpsib-...).",
                started.ElapsedMilliseconds, o.Host, o.Port, o.UserName, ex.Message);
        }
        catch (SmtpCommandException ex)
        {
            logger.LogError(ex, "SMTP ← REJECTED after {Ms} ms ({Error}, {Status}) for '{Subject}' to {Recipient}: {Reason}. " +
                "If it mentions the sender, Email:FromAddress must be a verified sender in your provider.",
                started.ElapsedMilliseconds, ex.ErrorCode, ex.StatusCode, subject, to, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "SMTP ← FAILED after {Ms} ms for '{Subject}' to {Recipient} via {Host}:{Port}: {Reason}",
                started.ElapsedMilliseconds, subject, to, o.Host, o.Port, ex.Message);
        }
    }
}