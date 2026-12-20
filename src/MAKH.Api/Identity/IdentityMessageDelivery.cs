using System.Net.Http.Json;

namespace MAKH.Api.Identity;

public sealed class IdentityMessageDelivery(HttpClient client, IConfiguration configuration)
{
    public Task SendEmailAsync(
        string recipient, string subject, string text, CancellationToken cancellationToken = default) =>
        SendEmailAsync(recipient, subject, text, null, cancellationToken);

    internal async Task SendEmailAsync(
        string recipient, string subject, string text, Uri? action, CancellationToken cancellationToken)
    {
        var endpoint = Endpoint("Mail:BaseUrl", "send.api.mailtrap.io", "/api/send");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("Api-Token", Required("Mail:ApiToken"));
        request.Content = JsonContent.Create(new
        {
            from = new { email = Required("Mail:FromEmail"), name = Required("Mail:FromName") },
            to = new[] { new { email = recipient } },
            subject,
            text = action is null ? text : $"{text}\n\nVerify your request: {action.AbsoluteUri}",
            html = TradingEmailTemplate.Render(subject, text, action),
        });
        await SendAsync(request, "Mailtrap", cancellationToken);
    }

    public async Task SendSmsAsync(string recipient, string text, CancellationToken cancellationToken = default)
    {
        var endpoint = Endpoint("Termii:BaseUrl", "api.ng.termii.com", "/api/sms/send");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Content = JsonContent.Create(new
        {
            to = recipient,
            from = Required("Termii:SenderId"),
            sms = text,
            type = "plain",
            channel = "generic",
            api_key = Required("Termii:ApiKey"),
        });
        await SendAsync(request, "Termii", cancellationToken);
    }

    private string Required(string key) =>
        configuration[key] is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Missing delivery configuration: {key}.");

    private Uri Endpoint(string key, string allowedHost, string path)
    {
        if (!Uri.TryCreate(Required(key), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.IdnHost, allowedHost, StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
        {
            throw new InvalidOperationException($"Invalid delivery endpoint configuration: {key}.");
        }

        return new UriBuilder(Uri.UriSchemeHttps, allowedHost) { Path = path }.Uri;
    }

    private async Task SendAsync(HttpRequestMessage request, string provider, CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{provider} delivery request was rejected.", null, response.StatusCode);
        }
    }
}
