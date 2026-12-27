using HhAutoApplier.Domain.Notifications;

namespace HhAutoApplier.Application.Notifications;

public sealed record WebPushContent(string Title, string Body, string Path)
{
    // Показать без звука (#240): так выбрано для события или сейчас тихие часы
    public bool Silent { get; init; }

    public static WebPushContent? For(NotificationKind kind) => kind switch
    {
        NotificationKind.Review => new("Нужна проверка", "Есть отклики на ручной проверке.", "/review"),
        NotificationKind.EmployerReply => new("Ответ работодателя", "Пришло приглашение или вопрос.", "/dialogs"),
        NotificationKind.ExternalLink => new("Внешняя анкета или тест", "Работодатель прислал ссылку на следующий шаг.", "/dialogs?tab=external"),
        NotificationKind.Captcha => new("Очередь остановлена", "На hh.ru появилась капча.", "/vacancies?status=Queued"),
        NotificationKind.SignedOut => new("Очередь остановлена", "Нужно войти в hh.ru.", "/vacancies?status=Queued"),
        NotificationKind.DailyLimit => new("Дневной лимит откликов", "Очередь продолжится завтра.", "/vacancies?status=Queued"),
        NotificationKind.Questionnaire => new("Анкета без ответа", "Отклик пропущен: LLM не ответила на анкету.", "/vacancies?status=Skipped"),
        NotificationKind.LlmUnavailable => new("Работа LLM", "Сбой, исчерпан лимит или связь восстановлена.", "/llm"),
        NotificationKind.LlmQuality => new("LLM часто ошибается", "Много ответов не прошло проверку.", "/llm"),
        NotificationKind.SourceBlocked => new("Сбор вакансий остановлен", "Сайт вакансий не отвечает или заблокировал сбор.", "/system"),
        _ => null,
    };
}
