using System.Security.Claims;
using HhAutoApplier.Api;
using HhAutoApplier.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Tests;

// Журнал HTTP-запросов (#184): что попадает в строку и чего в ней быть не должно
public class RequestLogTests
{
    private readonly Lines _lines = new();

    private async Task<DefaultHttpContext> Run(string method, string path, RequestDelegate? next = null, Action<HttpContext>? setup = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        setup?.Invoke(context);
        using var loggers = LoggerFactory.Create(b => b.AddProvider(_lines));
        await new RequestLog(next ?? (_ => Task.CompletedTask), loggers).InvokeAsync(context);
        return context;
    }

    private static ClaimsPrincipal User(params Claim[] claims) => new(new ClaimsIdentity(claims, "test"));

    [Fact]
    public async Task WritesMethodPathStatusAndTime_WithoutSecrets()
    {
        await Run("POST", "/api/dialogs/5/reply", context =>
        {
            context.Response.StatusCode = 409;
            context.User = User(new Claim(AuthClaims.Method, ApiKeyAuthenticationHandler.Name), new Claim(ClaimTypes.Name, "owner@secret.local"));
            return Task.CompletedTask;
        }, context =>
        {
            context.Request.QueryString = new QueryString("?search=secret");
            context.Request.Headers["X-Api-Key"] = "hh_secret";
            context.Request.Headers.Cookie = "hh_auth=secret";
            context.Request.Body = new MemoryStream("secret"u8.ToArray());
        });

        var (level, text) = Assert.Single(_lines.Written);
        Assert.Equal(LogLevel.Information, level);
        Assert.Matches(@"^Запрос POST /api/dialogs/5/reply → 409, \d+ мс, токен$", text);
        Assert.DoesNotContain("secret", text);
    }

    [Fact]
    public async Task Client_ByLoginMethod()
    {
        await Run("GET", "/api/me");
        await Run("GET", "/api/me", setup: c => c.User = User());

        Assert.EndsWith("без входа", _lines.Written[0].Text);
        Assert.EndsWith("вход по паролю", _lines.Written[1].Text);
    }

    [Theory]
    [InlineData("/health", 200, false)]
    [InlineData("/vacancies", 200, false)]
    [InlineData("/app.js", 304, false)]
    [InlineData("/health", 503, true)]
    [InlineData("/wp-login.php", 404, true)]
    [InlineData("/api/version", 200, true)]
    public async Task SkipsHealthAndPages_UnlessFailed(string path, int status, bool written)
    {
        await Run("GET", path, context =>
        {
            context.Response.StatusCode = status;
            // Как fallback веба: путь подменён, в журнале — исходный
            context.Request.Path = "/index.html";
            return Task.CompletedTask;
        });

        Assert.Equal(written, _lines.Written.Count == 1);
        Assert.All(_lines.Written, x => Assert.Contains($" {path} ", x.Text));
    }

    [Fact]
    public async Task Exception_Is500_AndRethrown()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("GET", "/api/queue", _ => throw new InvalidOperationException("текст ошибки")));

        var (level, text) = Assert.Single(_lines.Written);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("→ 500,", text);
    }

    [Fact]
    public async Task ClientGone_Is499()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => Run("GET", "/api/queue", _ => throw new OperationCanceledException(),
            c => c.RequestAborted = new CancellationToken(canceled: true)));

        var (level, text) = Assert.Single(_lines.Written);
        Assert.Equal(LogLevel.Information, level);
        Assert.Contains("→ 499,", text);
    }

    [Fact]
    public async Task ForeignInput_StaysOneShortLine()
    {
        await Run("GET\nЗапрос", "/api/x\nЗапрос GET /api/fake → 200" + new string('a', 5000));

        var text = Assert.Single(_lines.Written).Text;
        Assert.DoesNotContain('\n', text);
        Assert.True(text.Length < 300, text);
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public List<(LogLevel Level, string Text)> Written { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Written.Add((logLevel, formatter(state, exception)));

        public void Dispose()
        {
        }
    }
}
