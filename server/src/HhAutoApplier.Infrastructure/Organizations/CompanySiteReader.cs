using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Infrastructure.Sources.Hh;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Infrastructure.Organizations;

// Сайт компании для досье (#189): главная и до трёх страниц «о компании», «продукты», «контакты» того же сайта.
// Не открылся — не сбой: досье собирается без него. HttpClient — с PublicWebHandler
public sealed partial class CompanySiteReader
{
    private const int MaxPages = 3;

    private const int MaxBytes = 1_500_000;

    // Меньше — заглушка или страница, которую рисует скрипт
    private const int MinText = 200;

    // Разметка чужая: незакрытые теги не должны занять процессор надолго
    private const int ParseTimeout = 1000;

    private static readonly string[][] Topics =
    [
        ["о компании", "о нас", "about", "company", "kompan"],
        ["продукт", "услуг", "решени", "product", "service", "solution"],
        ["реквизит", "контакт", "contact", "rekvizit"],
    ];

    private readonly HttpClient _http;

    private readonly ILogger<CompanySiteReader> _logger;

    public CompanySiteReader(HttpClient http, IOptions<HhOptions> options, ILogger<CompanySiteReader> logger)
    {
        (_http, _logger) = (http, logger);
        _http.Timeout = TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(options.Value.UserAgent);
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9");
    }

    public async Task<IReadOnlyList<OrganizationPage>> ReadAsync(string site, CancellationToken ct)
    {
        if (!Uri.TryCreate(site.Contains("://") ? site : $"https://{site}", UriKind.Absolute, out var start) || !IsWeb(start)
            || await LoadAsync(start, ct) is not { } home)
            return [];

        var pages = new List<OrganizationPage>();
        try
        {
            Add(home.Url, home.Html);
            foreach (var link in Links(home.Html, home.Url))
                if (await LoadAsync(link, ct) is { } page && SameSite(page.Url, home.Url))
                    Add(page.Url, page.Html);
        }
        catch (RegexMatchTimeoutException)
        {
            _logger.LogInformation("Досье о компании: страница сайта {Host} не разобрана", home.Url.Host);
        }

        return pages;

        void Add(Uri url, string html)
        {
            var text = ToText(html);
            if (text.Length < MinText)
                return;
            var title = ToText(Title().Match(html).Groups[1].Value).ReplaceLineEndings(" ");
            pages.Add(new OrganizationPage(title == "" ? url.Host : title.Length > 150 ? title[..150] : title, url.ToString(), text));
        }
    }

    // null — не открылась или не HTML
    private async Task<(Uri Url, string Html)?> LoadAsync(Uri url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml"))
                return null;
            // Таймаут клиента при ResponseHeadersRead тело не покрывает
            using var body = CancellationTokenSource.CreateLinkedTokenSource(ct);
            body.CancelAfter(_http.Timeout);
            await using var stream = await response.Content.ReadAsStreamAsync(body.Token);
            var buffer = new byte[MaxBytes];
            var length = await stream.ReadAtLeastAsync(buffer, MaxBytes, throwOnEndOfStream: false, body.Token);
            return (response.RequestMessage?.RequestUri ?? url, Decode(buffer.AsSpan(0, length), response.Content.Headers.ContentType));
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogInformation("Досье о компании: страница сайта {Host} не открылась — {Reason}", url.Host, e.Message);
            return null;
        }
    }

    // Кодировка — из заголовка, иначе из <meta>: старые сайты бывают в windows-1251
    private static string Decode(ReadOnlySpan<byte> bytes, MediaTypeHeaderValue type)
    {
        var name = type.CharSet?.Trim('"', ' ');
        if (string.IsNullOrEmpty(name))
            name = Charset().Match(Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, 4096)])).Groups[1].Value;
        var encoding = Encoding.UTF8;
        if (name != "")
        {
            try
            {
                encoding = CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
            }
            catch (ArgumentException)
            {
                // Неизвестное имя — UTF-8
            }
        }

        return encoding.GetString(bytes);
    }

    // По одной ссылке на тему; тема ищется и в тексте ссылки, и в адресе
    public static IReadOnlyList<Uri> Links(string html, Uri home)
    {
        var links = Anchor().Matches(html)
            .Select(m => (Text: ToText(m.Groups[2].Value), Url: Uri.TryCreate(home, WebUtility.HtmlDecode(m.Groups[1].Value.Trim()), out var url) ? url : null))
            .Where(l => l.Url is not null && IsWeb(l.Url) && SameSite(l.Url, home) && l.Url.AbsolutePath.Length > 1 && !File().IsMatch(l.Url.AbsolutePath))
            .Select(l => (l.Text, Url: new Uri(l.Url!.GetLeftPart(UriPartial.Query)))).ToList();
        var found = new List<Uri>();
        foreach (var topic in Topics)
            // Короче адрес — ближе к разделу, а не к отдельной странице внутри него
            if (links.Where(l => l.Url.AbsolutePath != home.AbsolutePath && !found.Contains(l.Url)
                                 && topic.Any(w => $"{l.Text} {l.Url.AbsolutePath}".Contains(w, StringComparison.OrdinalIgnoreCase)))
                    .Select(l => l.Url).MinBy(u => u.ToString().Length) is { } link)
                found.Add(link);
        return found.Take(MaxPages).ToList();
    }

    // Текст страницы без разметки и повторов: меню и подвал встречаются по нескольку раз
    public static string ToText(string html)
    {
        var text = WebUtility.HtmlDecode(Tag().Replace(Block().Replace(Hidden().Replace(html, " "), "\n"), " "));
        return string.Join("\n", text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l != "").Distinct());
    }

    private static bool IsWeb(Uri url) => url.Scheme is "http" or "https" && url.IsDefaultPort;

    private static bool SameSite(Uri a, Uri b) => Host(a) == Host(b);

    private static string Host(Uri url) => url.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? url.IdnHost[4..].ToLowerInvariant() : url.IdnHost.ToLowerInvariant();

    [GeneratedRegex(@"<!--.*?-->|<(script|style|noscript|svg|template|title|iframe)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, matchTimeoutMilliseconds: ParseTimeout)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"</?(?:p|div|br|li|ul|ol|h[1-6]|tr|table|section|article|header|footer|nav|main|dt|dd|option)\b[^>]*>", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: ParseTimeout)]
    private static partial Regex Block();

    [GeneratedRegex("<[^>]*>", RegexOptions.None, matchTimeoutMilliseconds: ParseTimeout)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+", RegexOptions.None, matchTimeoutMilliseconds: ParseTimeout)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline, matchTimeoutMilliseconds: ParseTimeout)]
    private static partial Regex Title();

    [GeneratedRegex(@"<a\b[^>]*?\bhref\s*=\s*[""']([^""'#][^""']*)[""'][^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline, matchTimeoutMilliseconds: ParseTimeout)]
    private static partial Regex Anchor();

    [GeneratedRegex(@"<meta[^>]+charset\s*=\s*[""']?([\w-]+)", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: ParseTimeout)]
    private static partial Regex Charset();

    [GeneratedRegex(@"\.(?:pdf|docx?|xlsx?|pptx?|zip|rar|jpe?g|png|svg|webp|mp4)$", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: ParseTimeout)]
    private static partial Regex File();
}
