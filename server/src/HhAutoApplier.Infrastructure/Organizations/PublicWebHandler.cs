using System.Net;
using System.Net.Sockets;

namespace HhAutoApplier.Infrastructure.Organizations;

// Соединения только с публичными адресами интернета (#189): адрес сайта пишет работодатель, и он не должен открыть серверу
// localhost, домашнюю сеть или контейнеры рядом. Проверяется IP, к которому идёт соединение, — и после редиректа тоже.
// Без прокси: через него адрес назначения не виден
public static class PublicWebHandler
{
    public static SocketsHttpHandler Create() => new()
    {
        UseProxy = false,
        UseCookies = false,
        MaxAutomaticRedirections = 5,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = ConnectAsync,
    };

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
        if (port is not (80 or 443))
            throw new HttpRequestException($"порт {port} не разрешён");
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0 || !addresses.All(IsPublic))
            throw new HttpRequestException("адрес сайта не публичный");

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            // Глобальные адреса — 2000::/3; кроме документации и туннелей, внутри которых может быть частный IPv4
            return (b[0] & 0xE0) == 0x20 && !(b[0] == 0x20 && b[1] == 0x02) && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0)
                   && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8);

        return !(b[0] is 0 or 10 or 127 or >= 224
                 || b[0] == 100 && b[1] is >= 64 and < 128
                 || b[0] == 169 && b[1] == 254
                 || b[0] == 172 && b[1] is >= 16 and < 32
                 || b[0] == 192 && b[1] == 168
                 || b[0] == 192 && b[1] == 0 && b[2] is 0 or 2
                 || b[0] == 198 && b[1] is 18 or 19);
    }
}
