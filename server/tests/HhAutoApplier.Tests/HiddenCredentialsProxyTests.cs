using System.Net;
using System.Net.Sockets;
using System.Text;
using HhAutoApplier.Infrastructure.Links;

namespace HhAutoApplier.Tests;

// Логин и пароль прокси не попадают в тексты ошибок (#230), а вход на прокси работает как прежде
public class HiddenCredentialsProxyTests
{
    [Fact]
    public async Task ProxyRejects_ErrorHasNoCredentials()
    {
        using var server = new ProxyStub("407 Proxy Authentication Required");

        // Так было: .NET кладёт адрес прокси в исключение целиком
        var before = await Assert.ThrowsAsync<HttpRequestException>(() => GetAsync(server.Proxy()));
        Assert.Contains("s3cret", before.ToString());

        var after = await Assert.ThrowsAsync<HttpRequestException>(() => GetAsync(new HiddenCredentialsProxy(server.Proxy())));
        Assert.DoesNotContain("s3cret", after.ToString());
        Assert.DoesNotContain("proxy-user", after.ToString());
        Assert.Contains("407", after.Message);
    }

    [Fact]
    public async Task ProxyAsksForLogin_CredentialsAreStillSent()
    {
        using var server = new ProxyStub("407 Proxy Authentication Required");

        await Assert.ThrowsAsync<HttpRequestException>(() => GetAsync(new HiddenCredentialsProxy(server.Proxy())));

        var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes("proxy-user:s3cret"));
        Assert.Contains(server.Requests, r => r.Contains($"Proxy-Authorization: Basic {expected}", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Bypass_AndAddress_AsInOriginalProxy()
    {
        var proxy = new HiddenCredentialsProxy(new WebProxy("http://proxy-user:s3cret@proxy.local:10810", false, ["direct\\.example"]));

        Assert.True(proxy.IsBypassed(new Uri("https://direct.example/")));
        Assert.False(proxy.IsBypassed(new Uri("https://api.example/")));
        Assert.Equal("http://proxy.local:10810/", proxy.GetProxy(new Uri("https://api.example/"))!.ToString());
    }

    private static async Task GetAsync(IWebProxy proxy)
    {
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = proxy });
        await http.GetAsync("https://api.example/");
    }

    // Прокси, который на любой CONNECT отвечает одним и тем же и запоминает заголовки
    private sealed class ProxyStub : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly string _status;

        public ProxyStub(string status)
        {
            _status = status;
            _listener.Start();
            _ = AcceptAsync();
        }

        public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

        public WebProxy Proxy() => new($"http://proxy-user:s3cret@127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}")
        {
            Credentials = new NetworkCredential("proxy-user", "s3cret"),
        };

        public void Dispose() => _listener.Stop();

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
                    var head = new StringBuilder();
                    while (await reader.ReadLineAsync() is { Length: > 0 } line)
                        head.AppendLine(line);
                    Requests.Enqueue(head.ToString());
                    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {_status}\r\nProxy-Authenticate: Basic realm=\"proxy\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException)
            {
                // Тест закончился
            }
        }
    }
}
