using System.Threading.RateLimiting;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Infrastructure.Identity;

namespace HhAutoApplier.Api.Auth;

/// <summary>
/// Частота запросов на вход с одного адреса (#173), какой бы email в них ни был. За прокси адрес клиента даёт ProxySetup.
/// Auth:LoginRequestsPerMinute, по умолчанию 10.
/// </summary>
public static class LoginRateLimit
{
    public const string Policy = "login";

    public static IServiceCollection AddLoginRateLimit(this IServiceCollection services, IConfiguration config)
    {
        var limit = config.GetValue("Auth:LoginRequestsPerMinute", 10);
        return services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(Policy, context => RateLimitPartition.GetFixedWindowLimiter(
                LoginThrottle.ClientKey(context.Connection.RemoteIpAddress),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) }));
            o.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                await context.HttpContext.Response.WriteAsJsonAsync(new UnauthorizedError("Слишком много запросов на вход, попробуйте через минуту"), ct);
            };
        });
    }
}
