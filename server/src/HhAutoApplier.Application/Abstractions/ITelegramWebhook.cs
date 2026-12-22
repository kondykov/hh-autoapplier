namespace HhAutoApplier.Application.Abstractions;

// Приём обновлений Telegram через webhook (#145): контроллер передаёт запрос сюда, разбор и ответ боту — в Infrastructure
public interface ITelegramWebhook
{
    // false — бот выключен или работает через polling
    bool IsEnabled { get; }

    // Секрет из заголовка X-Telegram-Bot-Api-Secret-Token — тот, что сервер передал в setWebhook
    bool IsTrusted(string? secret);

    // Поставить обновление в очередь; false — очередь полна, запрос надо повторить
    bool TryAccept(string json);
}
