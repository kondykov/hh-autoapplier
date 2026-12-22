using Microsoft.AspNetCore.HttpOverrides;

namespace HhAutoApplier.Api;

/// <summary>
/// HTTPS завершает прокси перед приложением (Caddy на хосте): схему и адрес клиента он передаёт в X-Forwarded-Proto и
/// X-Forwarded-For (#172). Без них cookie входа остаётся без Secure, а все клиенты выглядят одним адресом.
/// Заголовкам верим только от доверенных адресов: loopback и сети из Proxy:TrustedNetworks (TRUSTED_PROXIES, CIDR через запятую).
/// </summary>
public static class ProxySetup
{
    public static IServiceCollection AddTrustedProxy(this IServiceCollection services, IConfiguration config)
    {
        var networks = (config["Proxy:TrustedNetworks"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(System.Net.IPNetwork.Parse)
            .ToList();
        return services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var network in networks)
                o.KnownIPNetworks.Add(network);
        });
    }
}
