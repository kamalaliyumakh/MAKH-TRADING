using System.Net;
using System.Text.Json;
using MAKH.Api.Identity;
using Xunit;

namespace MAKH.Api.SecurityTests;

public sealed class IdentityMessageDeliveryTests
{
    [Fact]
    public async Task UsesExpectedProviderEndpointsAndDoesNotFollowUnapprovedConfiguration()
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mail:BaseUrl"] = "https://send.api.mailtrap.io",
            ["Mail:ApiToken"] = "fixture-mail-token",
            ["Mail:FromEmail"] = "sender@example.test",
            ["Mail:FromName"] = "Trading",
            ["Termii:BaseUrl"] = "https://api.ng.termii.com/api",
            ["Termii:ApiKey"] = "fixture-sms-key",
            ["Termii:SenderId"] = "Trading",
        }).Build();
        using var handler = new Capture();
        using var client = new HttpClient(handler, disposeHandler: false);
        var delivery = new IdentityMessageDelivery(client, settings);

        await delivery.SendEmailAsync("recipient@example.test", "Verification", "Code: 012345", TestContextToken());
        Assert.Equal("https://send.api.mailtrap.io/api/send", handler.Url);
        Assert.Equal("fixture-mail-token", handler.MailToken);
        Assert.Equal("Code: 012345", handler.Body.GetProperty("text").GetString());
        var html = handler.Body.GetProperty("html").GetString();
        Assert.Contains("https://makhtradindemo.makh.ng/portal/makh-trading-logo.png", html);
        Assert.Contains("alt=\"MAKH Trading\"", html);
        Assert.Contains(">012345</strong>", html);

        await delivery.SendSmsAsync("2340000000000", "Code: 012345", TestContextToken());
        Assert.Equal("https://api.ng.termii.com/api/sms/send", handler.Url);
        Assert.Null(handler.MailToken);
        Assert.Equal("fixture-sms-key", handler.Body.GetProperty("api_key").GetString());

        await delivery.SendEmailAsync("recipient@example.test", "<script>alert(1)</script>",
            "Hello <img src=x>\nNext line", TestContextToken());
        var escaped = handler.Body.GetProperty("html").GetString();
        Assert.DoesNotContain("<script>", escaped);
        Assert.DoesNotContain("<img src=x>", escaped);
        Assert.Contains("&lt;img src=x&gt;<br>Next line", escaped);

        settings["Mail:BaseUrl"] = "https://example.test";
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            delivery.SendEmailAsync("recipient@example.test", "Verification", "Code: 012345", TestContextToken()));
        Assert.Equal(3, handler.RequestCount);
    }

    private static CancellationToken TestContextToken() => CancellationToken.None;

    private sealed class Capture : HttpMessageHandler
    {
        public string? Url { get; private set; }
        public string? MailToken { get; private set; }
        public JsonElement Body { get; private set; }
        public int RequestCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Url = request.RequestUri?.AbsoluteUri;
            MailToken = request.Headers.TryGetValues("Api-Token", out var values) ? values.Single() : null;
            Body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }
}
