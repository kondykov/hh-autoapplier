using System.Net;
using System.Net.Sockets;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure.Sources.Habr;
using HhAutoApplier.Infrastructure.Sources.Hh;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Tests;

// #260: разовый сбой сети — повтор, а не «сайт не отвечает»; причина в тексте настоящая
public class SiteRequestTests
{
    private static readonly IOptions<CollectorOptions> NoPauses = Options.Create(new CollectorOptions { DelayMinMs = 0, DelayMaxMs = 0 });

    private const string HhPage = """<template id="HH-Lux-InitialState">{"vacancySearchResult":{"totalResults":0,"vacancies":[]}}</template>""";

    private const string HabrFeed = """<?xml version="1.0" encoding="UTF-8"?><rss version="2.0"><channel><title>Вакансии</title></channel></rss>""";

    // Первые failures запросов срываются, дальше сайт отвечает
    private sealed class FlakySite(int failures, Func<Exception> error, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (++Requests <= failures)
                throw error();
            var body = request.RequestUri!.Host == "hh.ru" ? HhPage : HabrFeed;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body), RequestMessage = request });
        }
    }

    private static IVacancySource Source(string key, HttpMessageHandler site) => key == VacancySites.Hh
        ? new HhWebSource(new HttpClient(site), Options.Create(new HhOptions()), NoPauses, TimeProvider.System)
        : new HabrSource(new HttpClient(site), Options.Create(new HabrOptions()), NoPauses, TimeProvider.System);

    private static SearchProfile Search(string key) => SearchProfile.Create("dotnet", "C#", null, null, null, true, sources: [key]);

    // Так .NET сообщает о «Name or service not known»
    private static HttpRequestException Dns() =>
        new(HttpRequestError.NameResolutionError, "Name or service not known", new SocketException((int)SocketError.HostNotFound));

    [Theory]
    [InlineData(VacancySites.Hh, 1)]
    [InlineData(VacancySites.Hh, 2)]
    [InlineData(VacancySites.Habr, 1)]
    [InlineData(VacancySites.Habr, 2)]
    public async Task ShortFailure_Retried(string key, int failures)
    {
        var site = new FlakySite(failures, Dns);

        Assert.Empty((await Source(key, site).SearchAsync(Search(key), 0, null, default)).Vacancies);
        Assert.Equal(failures + 1, site.Requests);
    }

    [Theory]
    [InlineData(VacancySites.Hh)]
    [InlineData(VacancySites.Habr)]
    public async Task LongFailure_StopsThisSite_WithReason(string key)
    {
        var site = new FlakySite(int.MaxValue, Dns);
        var source = Source(key, site);

        var error = await Assert.ThrowsAsync<SourceUnreachableException>(() => source.SearchAsync(Search(key), 0, null, default));

        Assert.Equal((3, source.Name, "сервер не смог узнать адрес сайта (DNS), попыток: 3"), (site.Requests, error.SourceName, error.Reason));
    }

    public static TheoryData<Exception, string> Failures => new()
    {
        { new HttpRequestException(HttpRequestError.ConnectionError, "", new SocketException((int)SocketError.TryAgain)), "узнать адрес" },
        { new HttpRequestException(HttpRequestError.ConnectionError, "", new SocketException((int)SocketError.ConnectionRefused)), "нет соединения" },
        { new HttpRequestException(HttpRequestError.ProxyTunnelError, ""), "прокси" },
        { new HttpRequestException(HttpRequestError.SecureConnectionError, ""), "защищённое соединение" },
        { new HttpRequestException(HttpRequestError.ResponseEnded, ""), "прервалось" },
        { new TaskCanceledException("", new TimeoutException()), "вовремя" },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Reason_NamesRealCause(Exception failure, string expected)
    {
        var source = Source(VacancySites.Habr, new FlakySite(int.MaxValue, () => failure));
        var error = await Assert.ThrowsAsync<SourceUnreachableException>(() => source.SearchAsync(Search(VacancySites.Habr), 0, null, default));
        Assert.Contains(expected, error.Reason);
    }

    // Отказ сайта — это ответ: повторять его значит долбить сайт
    [Theory]
    [InlineData(VacancySites.Hh, HttpStatusCode.Forbidden)]
    [InlineData(VacancySites.Hh, HttpStatusCode.TooManyRequests)]
    [InlineData(VacancySites.Hh, HttpStatusCode.BadGateway)]
    [InlineData(VacancySites.Habr, HttpStatusCode.Forbidden)]
    [InlineData(VacancySites.Habr, HttpStatusCode.TooManyRequests)]
    public async Task Refusal_NotRetried(string key, HttpStatusCode status)
    {
        var site = new FlakySite(0, Dns, status);
        await Assert.ThrowsAsync<SourceBlockedException>(() => Source(key, site).SearchAsync(Search(key), 0, null, default));
        Assert.Equal(1, site.Requests);
    }

    [Fact]
    public async Task Cancelled_NotRetried()
    {
        using var stop = new CancellationTokenSource();
        var site = new FlakySite(int.MaxValue, () =>
        {
            stop.Cancel();
            return new TaskCanceledException();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Source(VacancySites.Hh, site).SearchAsync(Search(VacancySites.Hh), 0, null, stop.Token));
        Assert.Equal(1, site.Requests);
    }
}
