using HhAutoApplier.Domain.Organizations;

namespace HhAutoApplier.Application.Abstractions;

// Порт сбора досье о компании (#189). Две реализации, выбор — OrganizationSearchOptions.Engine: своя обвязка (сервер сам читает
// страницы, пишет любая модель через ILlmClient) или Gemini, который ищет в Google сам
public interface IOrganizationSearch
{
    // OrganizationSearchOptions.Own или Google
    string Engine { get; }

    bool IsConfigured { get; }

    // Пусто — модель выбирает маршрут или пользователь
    string Model { get; }

    int UsedToday { get; }

    // 0 — без ограничения
    int DailyLimit { get; }

    // LlmUnavailableException — не настроен, исчерпан лимит, не открылись источники, провайдер не ответил
    Task<OrganizationSearchAnswer> SearchAsync(OrganizationQuestion question, CancellationToken ct);
}

// Provider — подключение LLM, выбранное пользователем; null — маршрут сервера. Вакансии — свежие первыми
public record OrganizationQuestion(string Name, IReadOnlyList<OrganizationVacancy> Vacancies, string? Provider = null);

public record OrganizationVacancy(string Id, string Site, string Title, string Area, string Url, string Description);

// Problem — почему ответ не годится, null — годится. Prompt и Journal — что писать в журнал LlmCalls о запросе и ответе.
// Connection — подключение, на которое записать расход
public record OrganizationSearchAnswer(string Text, IReadOnlyList<OrganizationSource> Sources, string SuggestionsHtml, string? Problem,
    string Model, int PromptTokens, int CompletionTokens, string Prompt, string Journal, string? Connection);
