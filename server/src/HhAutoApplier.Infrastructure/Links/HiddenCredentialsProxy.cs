using System.Net;

namespace HhAutoApplier.Infrastructure.Links;

// Прокси из HTTPS_PROXY, адрес которого не содержит логина и пароля (#230). .NET пишет адрес прокси в текст исключения
// («The proxy tunnel request to proxy '…' failed»), а тексты ошибок уходят в журнал, в LlmCalls и в уведомления.
// Вход на прокси прежний: HTTP-клиенты берут логин и пароль из Credentials, а не из адреса
public sealed class HiddenCredentialsProxy(IWebProxy inner) : IWebProxy
{
    // Прокси с учётными данными в адресе — для проверки связи (LinkProber): она подключается к нему сама
    public IWebProxy Inner => inner;

    public ICredentials? Credentials
    {
        get => inner.Credentials;
        set => inner.Credentials = value;
    }

    public Uri? GetProxy(Uri destination) => inner.GetProxy(destination) is { } proxy ? WithoutCredentials(proxy) : null;

    public bool IsBypassed(Uri host) => inner.IsBypassed(host);

    // Для всех HTTP-клиентов приложения; вызывать до их создания. Повторный вызов ничего не меняет
    public static HiddenCredentialsProxy UseByDefault()
    {
        if (HttpClient.DefaultProxy is not HiddenCredentialsProxy proxy)
            HttpClient.DefaultProxy = proxy = new HiddenCredentialsProxy(HttpClient.DefaultProxy);
        return proxy;
    }

    private static Uri WithoutCredentials(Uri proxy) =>
        proxy.UserInfo.Length == 0 ? proxy : new UriBuilder(proxy) { UserName = "", Password = "" }.Uri;
}
