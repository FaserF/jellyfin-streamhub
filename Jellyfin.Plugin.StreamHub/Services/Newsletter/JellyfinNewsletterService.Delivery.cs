using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamHub.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamHub.Services.Newsletter;

public sealed partial class JellyfinNewsletterService
{
    private static readonly JsonSerializerOptions GraphJsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private async Task SendEmailAsync(
        PluginConfiguration config,
        IReadOnlyList<string> recipients,
        string subject,
        string htmlBody,
        string? unsubscribeUrl,
        CancellationToken cancellationToken)
    {
        var mode = (config.NewsletterEmailTransport ?? "auto").Trim().ToLowerInvariant();
        var hasGraph = !string.IsNullOrWhiteSpace(config.NewsletterGraphTenantId) &&
                       !string.IsNullOrWhiteSpace(config.NewsletterGraphClientId) &&
                       !string.IsNullOrWhiteSpace(config.NewsletterGraphClientSecret) &&
                       !string.IsNullOrWhiteSpace(config.NewsletterGraphSenderUpn);

        if (mode == "graph")
        {
            await SendGraphAsync(config, recipients, subject, htmlBody, unsubscribeUrl, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            await SendSmtpAsync(config, recipients, subject, htmlBody, unsubscribeUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (mode == "auto" && hasGraph && ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "SMTP delivery failed; falling back to Microsoft Graph Mail.Send.");
            await SendGraphAsync(config, recipients, subject, htmlBody, unsubscribeUrl, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendGraphAsync(
        PluginConfiguration config,
        IReadOnlyList<string> recipients,
        string subject,
        string htmlBody,
        string? unsubscribeUrl,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient();
        var tokenUrl = $"https://login.microsoftonline.com/{Uri.EscapeDataString(config.NewsletterGraphTenantId.Trim())}/oauth2/v2.0/token";
        using var tokenForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = config.NewsletterGraphClientId.Trim(),
            ["client_secret"] = config.NewsletterGraphClientSecret.Trim(),
            ["scope"] = "https://graph.microsoft.com/.default",
            ["grant_type"] = "client_credentials"
        });
        using var tokenResp = await client.PostAsync(tokenUrl, tokenForm, cancellationToken).ConfigureAwait(false);
        tokenResp.EnsureSuccessStatusCode();
        using var tokenDoc = JsonDocument.Parse(await tokenResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var accessToken = tokenDoc.RootElement.GetProperty("access_token").GetString();

        var mailUrl = $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(config.NewsletterGraphSenderUpn.Trim())}/sendMail";
        var headers = !string.IsNullOrWhiteSpace(unsubscribeUrl)
            ? new[]
            {
                new { name = "List-Unsubscribe", value = $"<{unsubscribeUrl}>" },
                new { name = "List-Unsubscribe-Post", value = "List-Unsubscribe=One-Click" }
            }
            : null;
        var payload = new
        {
            message = new
            {
                subject,
                body = new { contentType = "HTML", content = htmlBody },
                toRecipients = recipients.Select(r => new { emailAddress = new { address = r } }).ToArray(),
                internetMessageHeaders = headers
            },
            saveToSentItems = false
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload, GraphJsonOptions), Encoding.UTF8, "application/json");
        using var mailReq = new HttpRequestMessage(HttpMethod.Post, mailUrl)
        {
            Content = content
        };
        mailReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var mailResp = await client.SendAsync(mailReq, cancellationToken).ConfigureAwait(false);
        mailResp.EnsureSuccessStatusCode();
    }

    private static async Task SendSmtpAsync(
        PluginConfiguration config,
        IReadOnlyList<string> recipients,
        string subject,
        string htmlBody,
        string? unsubscribeUrl,
        CancellationToken cancellationToken)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(string.IsNullOrWhiteSpace(config.NewsletterSenderEmail) ? "noreply@example.com" : config.NewsletterSenderEmail),
            Subject = subject,
            SubjectEncoding = Encoding.UTF8,
            Body = htmlBody,
            BodyEncoding = Encoding.UTF8,
            HeadersEncoding = Encoding.UTF8,
            IsBodyHtml = true
        };
        if (!string.IsNullOrWhiteSpace(unsubscribeUrl))
        {
            message.Headers.Add("List-Unsubscribe", $"<{unsubscribeUrl}>");
            message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }

        foreach (var r in recipients)
        {
            message.To.Add(r);
        }

        using var client = new SmtpClient(config.NewsletterSmtpHost, config.NewsletterSmtpPort > 0 ? config.NewsletterSmtpPort : 25)
        {
            EnableSsl = config.NewsletterSmtpUseSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Timeout = 15000
        };
        if (!string.IsNullOrWhiteSpace(config.NewsletterSmtpUser))
        {
            client.Credentials = new NetworkCredential(config.NewsletterSmtpUser, config.NewsletterSmtpPass);
        }

        using var smtpCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        smtpCts.CancelAfter(TimeSpan.FromSeconds(15));
        await client.SendMailAsync(message, smtpCts.Token).ConfigureAwait(false);
    }

    private static string? BuildItemUrl(string? jfUrl, Guid id) =>
        string.IsNullOrWhiteSpace(jfUrl) ? null : $"{jfUrl}/web/#/details?id={id:N}";

    private static List<string> SplitCsv(string? csv) =>
        (csv ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
