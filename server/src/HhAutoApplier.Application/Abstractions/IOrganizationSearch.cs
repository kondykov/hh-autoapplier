using HhAutoApplier.Domain.Organizations;

namespace HhAutoApplier.Application.Abstractions;

// Порт к модели с поиском в интернете (#189). Отдельно от ILlmClient: у OpenAI-совместимого API поиска Google нет
public interface IOrganizationSearch
{
    bool IsConfigured { get; }

    string Model { get; }

    int UsedToday { get; }

    // 0 — без ограничения
    int DailyLimit { get; }

    // LlmUnavailableException — не настроен, исчерпан лимит, провайдер не ответил
    Task<OrganizationSearchAnswer> SearchAsync(string instruction, string question, CancellationToken ct);
}

// Complete = false — ответ оборван (лимит токенов, фильтр)
public record OrganizationSearchAnswer(string Text, IReadOnlyList<OrganizationSource> Sources, string SuggestionsHtml, bool Complete,
    string Model, int PromptTokens, int CompletionTokens);
