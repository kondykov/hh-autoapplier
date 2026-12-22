using System.Diagnostics;
using HhAutoApplier.Api.Auth;

namespace HhAutoApplier.Api;

/// <summary>
/// Журнал HTTP-запросов (#184): метод, путь, статус, время и способ входа — одной строкой в лог приложения. Строка запроса,
/// заголовки и тела не пишутся: в них токены, cookie, пароли, поиск и переписка. Проверка живости и удачная раздача страниц
/// веба пропускаются — их много, а для разбора сбоев они не нужны.
/// </summary>
public class RequestLog(RequestDelegate next, ILoggerFactory loggers)
{
    // Своя категория: уровень меняется отдельно (Logging:LogLevel:HhAutoApplier.Http)
    public const string Category = "HhAutoApplier.Http";

    private const int MaxPath = 200;

    private readonly ILogger _logger = loggers.CreateLogger(Category);

    public async Task InvokeAsync(HttpContext context)
    {
        // До обработчиков: fallback веба подменяет путь на /index.html
        var path = context.Request.Path;
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        catch (Exception)
        {
            // Клиент ушёл, не дождавшись ответа, — 499, как у nginx; иначе ответом станет 500
            Write(context, path, context.RequestAborted.IsCancellationRequested ? 499 : StatusCodes.Status500InternalServerError, started);
            throw;
        }

        Write(context, path, context.Response.StatusCode, started);
    }

    private void Write(HttpContext context, PathString path, int status, long started)
    {
        if (status < 400 && !IsServerPath(path))
            return;

        var level = status >= 500 ? LogLevel.Warning : LogLevel.Information;
        _logger.Log(level, "Запрос {Method} {Path} → {Status}, {Elapsed} мс, {Client}",
            Method(context.Request.Method), Shown(path), status, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, Client(context));
    }

    private static bool IsServerPath(PathString path) =>
        path.StartsWithSegments("/api") || path.StartsWithSegments("/openapi") || path.StartsWithSegments("/scalar");

    // Метод и путь присылает кто угодно: перевод строки в пути остаётся закодированным и не подделает запись журнала
    private static string Shown(PathString path)
    {
        var text = path.ToUriComponent();
        return text.Length <= MaxPath ? text : text[..MaxPath] + "…";
    }

    private static string Method(string method) => method.Length <= 10 && method.All(char.IsAsciiLetter) ? method : "?";

    // Расширение ходит с токеном, веб — с cookie после входа по паролю
    private static string Client(HttpContext context) =>
        context.User.Identity?.IsAuthenticated != true ? "без входа"
        : context.User.HasClaim(AuthClaims.Method, ApiKeyAuthenticationHandler.Name) ? "токен"
        : "вход по паролю";
}
