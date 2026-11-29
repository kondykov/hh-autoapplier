using System.Net;
using System.Security.Cryptography;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Infrastructure.WebPush;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Tests;

public class WebPushTransportTests
{
    [Fact]
    public async Task EncryptsPayloadAndClassifiesTemporaryAndExpiredResponses()
    {
        using var serverKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var browserKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var server = serverKey.ExportParameters(true);
        var browser = browserKey.ExportParameters(false);
        var settings = Options.Create(new WebPushOptions
        {
            PublicKey = Encode([4, .. server.Q.X!, .. server.Q.Y!]),
            PrivateKey = Encode(server.D!),
            Subject = "mailto:push@test.local",
        });
        const string url = "https://fcm.googleapis.com/fcm/send/test";
        var device = new WebPushSubscription(Guid.NewGuid(), url,
            Encode([4, .. browser.Q.X!, .. browser.Q.Y!]), Encode(RandomNumberGenerator.GetBytes(16)));
        var handler = new FakeProvider(url);
        var transport = new WebPushTransport(handler, settings);
        var content = WebPushContent.For(NotificationKind.ExternalLink)!;

        Assert.Equal(WebPushOutcome.Sent, await transport.SendAsync(device, content, 1, TimeSpan.FromMinutes(5), default));
        handler.Status = HttpStatusCode.TooManyRequests;
        Assert.Equal(WebPushOutcome.Retry, await transport.SendAsync(device, content, 1, TimeSpan.FromMinutes(5), default));
        handler.Status = HttpStatusCode.Gone;
        Assert.Equal(WebPushOutcome.Expired, await transport.SendAsync(device, content, 1, TimeSpan.FromMinutes(5), default));
        Assert.Equal(3, handler.Requests);
    }

    private static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class FakeProvider(string url) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.Created;
        public int Requests { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(url, request.RequestUri!.AbsoluteUri);
            Assert.Equal("vapid", request.Headers.Authorization?.Scheme);
            Assert.Equal("aes128gcm", Assert.Single(request.Content!.Headers.ContentEncoding));
            Assert.NotEmpty(await request.Content.ReadAsByteArrayAsync(ct));
            return new HttpResponseMessage(Status);
        }
    }
}
