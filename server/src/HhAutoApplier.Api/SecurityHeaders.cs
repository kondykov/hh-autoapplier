namespace HhAutoApplier.Api;

/// <summary>
/// Заголовки безопасности (#172). Фреймы — только свои: витрина /kit показывает страницу во фрейме. HSTS добавляет UseHsts
/// и только по HTTPS. Документация API (Scalar) собрана на встроенных скриптах — у неё без CSP, данных в ней нет.
/// </summary>
public static class SecurityHeaders
{
    // data: — значок страницы; blob и встроенные скрипты вебу не нужны
    private const string Csp =
        "default-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'self'";

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "SAMEORIGIN";
        headers["Referrer-Policy"] = "same-origin";
        if (!context.Request.Path.StartsWithSegments("/scalar"))
            headers.ContentSecurityPolicy = Csp;
        return next(context);
    });
}
