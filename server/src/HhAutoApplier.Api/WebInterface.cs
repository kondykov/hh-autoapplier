using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace HhAutoApplier.Api;

/// <summary>
/// Веб-интерфейс (#46, #130): сборка web/ (npm run build:web) в wwwroot. Страницы — без входа: данных в них нет, вход они
/// спрашивают сами. Разделы — на путях (/vacancies?status=Queued), поэтому index.html отдаётся на любой путь без расширения,
/// кроме API, /health и документации API: неизвестный /api/... остаётся 404, а не страницей.
/// </summary>
public static partial class WebInterface
{
    // Всё, что не начинается с путей сервера (API, проверка живости, документация API). Регистр ограничение regex
    // маршрута не учитывает: /API/x — тоже не страница
    private const string NotServer = "^(?!(api|health|openapi|scalar)(/|$)).*$";

    // Отпечаток содержимого в имени (app.5PWVXN45.js): файл с таким именем не меняется — кэш на год.
    // Остальное (index.html и старые review.html/dialogs.html) — с проверкой при каждом открытии: так браузер узнаёт новую сборку
    [GeneratedRegex(@"\.[A-Z0-9]{8}\.[a-z0-9]+(\.map)?$")]
    private static partial Regex Fingerprinted();

    // Прежний интерфейс (#248) — отдельная сборка web/old рядом с новой, по тем же адресам: какую страницу отдать, решает cookie.
    // Выбор на сервере, а не в скрипте страницы: вернуться можно и тогда, когда новая не открывается
    private const string UiCookie = "ui";
    private const string OldUi = "old";

    private static string Page(HttpContext context) => context.Request.Cookies[UiCookie] == OldUi ? "/old/index.html" : "/index.html";

    private static readonly StaticFileOptions Files = new()
    {
        OnPrepareResponse = context => context.Context.Response.Headers[HeaderNames.CacheControl] =
            Fingerprinted().IsMatch(context.File.Name) ? "public, max-age=31536000, immutable" : "no-cache",
    };

    /// <summary>Статика wwwroot; «/» — index.html нового или прежнего интерфейса.</summary>
    public static WebApplication UseWebInterface(this WebApplication app)
    {
        app.Use((context, next) =>
        {
            if (context.Request.Path == "/") context.Request.Path = Page(context);
            return next(context);
        });
        app.UseStaticFiles(Files);
        return app;
    }

    /// <summary>index.html на пути разделов: обновление страницы на /vacancies открывает тот же раздел.</summary>
    public static WebApplication MapWebInterface(this WebApplication app)
    {
        // Обычные ссылки: открываются и без скриптов страницы, и до входа
        app.MapGet("/ui/{name:regex(^(old|new)$)}", (string name, HttpContext context) =>
        {
            if (name == OldUi)
                context.Response.Cookies.Append(UiCookie, OldUi, new CookieOptions
                {
                    MaxAge = TimeSpan.FromDays(365),
                    HttpOnly = true,
                    Secure = context.Request.IsHttps,
                    SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax,
                });
            else context.Response.Cookies.Delete(UiCookie);
            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            // Обратно в тот же раздел: адреса у интерфейсов общие
            var back = Uri.TryCreate(context.Request.Headers.Referer, UriKind.Absolute, out var from)
                && from.Authority == context.Request.Host.Value && !from.AbsolutePath.StartsWith("//") ? from.PathAndQuery : "/";
            return Results.LocalRedirect(back);
        }).AllowAnonymous().ExcludeFromDescription();

        var page = ((IEndpointRouteBuilder)app).CreateApplicationBuilder();
        page.Use((context, next) =>
        {
            context.Request.Path = Page(context);
            // Иначе статика уступит уже выбранному маршруту
            context.SetEndpoint(null);
            return next(context);
        });
        page.UseStaticFiles(Files);
        // nonfile — путь без расширения (файлы отдаёт статика, отсутствующий файл — 404); fallback — после всех маршрутов API
        app.MapFallback($"{{*path:nonfile:regex({NotServer})}}", page.Build()).AllowAnonymous();
        return app;
    }
}
