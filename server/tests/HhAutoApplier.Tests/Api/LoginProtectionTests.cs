using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HhAutoApplier.Infrastructure.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace HhAutoApplier.Tests.Api;

// Вход за прокси (#172), ограничение частоты и неудачных попыток по адресу клиента (#173), заголовки безопасности
[Collection(ApiCollection.Name)]
public class LoginProtectionTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Gateway = "172.18.0.1";

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // Приложение, которое видит соединение с заданного адреса; доверенный прокси — сеть Docker, как в docker-compose.yml
    private WebApplicationFactory<Program> App(string connectionFrom, int perMinute = 1000) => factory.WithWebHostBuilder(b =>
    {
        b.UseSetting("Proxy:TrustedNetworks", "172.16.0.0/12");
        b.UseSetting("Auth:LoginRequestsPerMinute", perMinute.ToString());
        b.ConfigureServices(s => s.AddSingleton<IStartupFilter>(new ConnectionAddress(IPAddress.Parse(connectionFrom))));
    });

    private static HttpClient Client(WebApplicationFactory<Program> app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("http://hh.example"),
        HandleCookies = false,
    });

    private static Task<HttpResponseMessage> Login(HttpClient client, string password, string forwardedFor = "203.0.113.1",
        string proto = "https", string email = ApiFactory.AdminEmail)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { email, password }) };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        request.Headers.Add("X-Forwarded-Proto", proto);
        return client.SendAsync(request);
    }

    private static string AuthCookie(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("hh_auth=", StringComparison.Ordinal));

    [Theory]
    [InlineData(Gateway, "https", true)]
    [InlineData(Gateway, "http", false)]
    // Клиент домашней сети напрямую: его X-Forwarded-* не доверяем
    [InlineData("192.168.0.50", "https", false)]
    public async Task Cookie_SecureOnlyBehindTrustedHttpsProxy(string connectionFrom, string proto, bool secure)
    {
        await using var app = App(connectionFrom);
        var response = await Login(Client(app), ApiFactory.AdminPassword, proto: proto);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(secure, AuthCookie(response).Contains("; secure", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(secure, response.Headers.Contains("Strict-Transport-Security"));
    }

    [Fact]
    public async Task FailedLogins_LockOnlyThatAddress()
    {
        await using var app = App(Gateway);
        var client = Client(app);
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong-password", "203.0.113.1")).StatusCode);

        var locked = await Login(client, ApiFactory.AdminPassword, "203.0.113.1");
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Contains("попыток", await locked.Content.ReadAsStringAsync());

        // Владелец со своего адреса входит
        Assert.Equal(HttpStatusCode.OK, (await Login(client, ApiFactory.AdminPassword, "198.51.100.7")).StatusCode);
    }

    [Fact]
    public async Task UnknownEmail_LockedTheSameWay()
    {
        await using var app = App(Gateway);
        var client = Client(app);
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            Assert.DoesNotContain("попыток", await (await Login(client, "wrong-password", email: "nobody@test.local")).Content.ReadAsStringAsync());

        Assert.Contains("попыток", await (await Login(client, "wrong-password", email: "nobody@test.local")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LoginRate_LimitedPerClientAddress()
    {
        await using var app = App(Gateway, perMinute: 3);
        var client = Client(app);
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong-password", email: $"u{i}@test.local")).StatusCode);

        var rejected = await Login(client, ApiFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.True(rejected.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Contains("Слишком много", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());

        Assert.Equal(HttpStatusCode.OK, (await Login(client, ApiFactory.AdminPassword, "198.51.100.7")).StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/health")]
    [InlineData("/api/stats")]
    public async Task SecurityHeaders_OnPagesAndApi(string path)
    {
        var headers = (await factory.CreateClient().GetAsync(path)).Headers;
        Assert.Equal("nosniff", Assert.Single(headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("SAMEORIGIN", Assert.Single(headers.GetValues("X-Frame-Options")));
        var csp = Assert.Single(headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'self'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
    }

    // Встроенный скрипт или обработчик CSP не выполнит: их не должно быть в странице
    [Fact]
    public async Task IndexPage_HasNoInlineScripts()
    {
        var html = await factory.CreateClient().GetStringAsync("/");
        Assert.DoesNotMatch("<script(?![^>]*\\ssrc=)", html);
        Assert.DoesNotMatch("<style|\\son[a-z]+=", html);
    }

    private sealed class ConnectionAddress(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = address;
                return following(context);
            });
            next(app);
        };
    }
}

public class LoginThrottleTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void ReopensAfterWindow_SuccessResets()
    {
        var clock = new Clock();
        var throttle = new LoginThrottle(clock);
        var ip = IPAddress.Parse("203.0.113.1");
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            Assert.True(throttle.TryBegin("A@test.local", ip));
        Assert.False(throttle.TryBegin("a@TEST.local", ip));

        clock.Now += LoginThrottle.Window;
        Assert.True(throttle.TryBegin("a@test.local", ip));
        throttle.Succeeded("a@test.local", ip);
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            Assert.True(throttle.TryBegin("a@test.local", ip));
    }

    [Fact]
    public void ClientKey_Ipv6BySubnet_MappedIpv4AsIpv4()
    {
        static string Key(string ip) => LoginThrottle.ClientKey(IPAddress.Parse(ip));
        Assert.Equal(Key("2001:db8:1:2::1"), Key("2001:db8:1:2:ffff::9"));
        Assert.NotEqual(Key("2001:db8:1:2::1"), Key("2001:db8:1:3::1"));
        Assert.Equal(Key("203.0.113.1"), Key("::ffff:203.0.113.1"));
    }
}
