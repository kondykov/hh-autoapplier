using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Domain.Notifications;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Infrastructure.WebPush;

internal enum WebPushOutcome
{
    Sent, Expired, Retry, Rejected,
}

internal interface IWebPushTransport
{
    Task<WebPushOutcome> SendAsync(WebPushSubscription device, WebPushContent content, long notificationId, TimeSpan ttl, CancellationToken ct);
}

internal sealed class WebPushTransport(IHttpClientFactory clients, IOptions<WebPushOptions> settings) : IWebPushTransport
{
    public const string ClientName = "WebPush";

    public async Task<WebPushOutcome> SendAsync(WebPushSubscription device, WebPushContent content,
        long notificationId, TimeSpan ttl, CancellationToken ct)
    {
        if (WebPushEndpoint.Parse(device.Endpoint) is not { } endpoint)
            return WebPushOutcome.Rejected;

        using var http = clients.CreateClient(ClientName);
        var client = new PushServiceClient(http) { AutoRetryAfter = false };
        var options = settings.Value;
        var message = new PushMessage(JsonSerializer.Serialize(new
        {
            title = content.Title,
            body = content.Body,
            path = content.Path,
            silent = content.Silent,
            tag = $"hh-{notificationId}",
        }))
        { TimeToLive = (int)ttl.TotalSeconds };
        var subscription = new PushSubscription
        {
            Endpoint = endpoint.AbsoluteUri,
            Keys = new Dictionary<string, string> { ["p256dh"] = device.PublicKey, ["auth"] = device.AuthSecret },
        };
        try
        {
            using var auth = new VapidAuthentication(options.PublicKey, options.PrivateKey) { Subject = options.Subject };
            await client.RequestPushMessageDeliveryAsync(subscription, message, auth, ct);
            return WebPushOutcome.Sent;
        }
        catch (PushServiceClientException e) when (e.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
        {
            return WebPushOutcome.Expired;
        }
        catch (PushServiceClientException e)
        {
            return e.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)e.StatusCode >= 500
                ? WebPushOutcome.Retry
                : WebPushOutcome.Rejected;
        }
        catch (HttpRequestException)
        {
            return WebPushOutcome.Retry;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return WebPushOutcome.Retry;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or CryptographicException)
        {
            return WebPushOutcome.Rejected;
        }
    }
}
