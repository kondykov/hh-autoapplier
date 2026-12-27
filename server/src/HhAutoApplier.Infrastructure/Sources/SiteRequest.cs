using System.Net.Sockets;
using HhAutoApplier.Application.Abstractions;

namespace HhAutoApplier.Infrastructure.Sources;

// Запрос к сайту вакансий с повтором при сбое сети: одна потерянная DNS-посылка не должна останавливать сбор (#260).
// Повторяется только то, на что сайт не ответил: капча, отказ и 5xx — уже ответ, их разбирает источник
internal static class SiteRequest
{
    private const int Attempts = 3;

    // Между попытками — обычная пауза сбора. Попытки кончились — SourceUnreachableException: остановка только этого сайта
    public static async Task<HttpResponseMessage> GetAsync(HttpClient http, string url, string site, CollectorOptions pause, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await http.GetAsync(url, ct);
            }
            catch (Exception e) when (e is HttpRequestException { StatusCode: null } || e is OperationCanceledException && !ct.IsCancellationRequested)
            {
                if (attempt == Attempts)
                    throw new SourceUnreachableException(site, $"{Reason(e)}, попыток: {Attempts}", e);
            }

            await Task.Delay(Random.Shared.Next(pause.DelayMinMs, Math.Max(pause.DelayMinMs, pause.DelayMaxMs) + 1), ct);
        }
    }

    // «Временная ошибка DNS» приходит как ConnectionError с TryAgain внутри
    private static string Reason(Exception e) => e switch
    {
        OperationCanceledException => "сайт не ответил вовремя",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }
            or { InnerException: SocketException { SocketErrorCode: SocketError.TryAgain or SocketError.HostNotFound or SocketError.NoData } }
            => "сервер не смог узнать адрес сайта (DNS)",
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => "не отвечает прокси",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "не удалось установить защищённое соединение с сайтом",
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError } => "нет соединения с сайтом",
        _ => "соединение с сайтом прервалось",
    };
}
