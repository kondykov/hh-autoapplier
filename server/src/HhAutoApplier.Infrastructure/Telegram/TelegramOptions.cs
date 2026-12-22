namespace HhAutoApplier.Infrastructure.Telegram;

// Как бот получает сообщения и нажатия (#145)
public enum TelegramMode
{
    // Сервер сам опрашивает Telegram: работает без адреса в интернете
    Polling,

    // Telegram присылает обновления на адрес сервера (нужен HTTPS)
    Webhook,
}

public class TelegramOptions
{
    public const string Section = "Telegram";

    // Токен от @BotFather, только из .env (TELEGRAM_BOT_TOKEN); пустой — бот выключен
    public string? BotToken { get; set; }

    public TelegramMode Mode { get; set; } = TelegramMode.Polling;

    // Полный адрес приёма: https://<домен>/api/telegram/webhook
    public string? WebhookUrl { get; set; }

    // Секрет, который Telegram возвращает в заголовке каждого запроса; только из .env
    public string? WebhookSecret { get; set; }

    // Long polling: Telegram держит запрос до появления сообщений, но не дольше этого
    public int PollTimeoutSeconds { get; set; } = 30;

    // Как часто проверять outbox уведомлений
    public int SendIntervalSeconds { get; set; } = 5;

    public const string WebhookPath = "/api/telegram/webhook";

    // Webhook включён и настроен верно; иначе бот работает через polling
    public bool UseWebhook => Mode == TelegramMode.Webhook && !string.IsNullOrWhiteSpace(BotToken) && WebhookProblem() is null;

    // Что не так с настройками webhook; null — всё верно. Правила адреса и секрета — из описания setWebhook в Bot API
    public string? WebhookProblem()
    {
        if (!Uri.TryCreate(WebhookUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            return "TELEGRAM_WEBHOOK_URL — нужен полный адрес https://…";
        if (url.Port is not (443 or 80 or 88 or 8443))
            return "TELEGRAM_WEBHOOK_URL — Telegram принимает только порты 443, 80, 88 и 8443";
        if (url.AbsolutePath != WebhookPath)
            return $"TELEGRAM_WEBHOOK_URL — путь должен быть {WebhookPath}";
        if (WebhookSecret is not { Length: >= 16 and <= 256 } secret || !secret.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            return "TELEGRAM_WEBHOOK_SECRET — от 16 до 256 знаков: латинские буквы, цифры, «_» и «-»";
        return null;
    }
}
