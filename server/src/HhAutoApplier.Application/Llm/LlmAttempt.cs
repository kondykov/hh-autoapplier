using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Llm;

namespace HhAutoApplier.Application.Llm;

// Один запрос конвейера к LLM ради владельца отклика или сообщения: отправка моделью, которую он выбрал для задачи,
// и строка журнала LlmCalls об итоге. Subject — вакансия или чат, о которых запрос
internal sealed record LlmAttempt(string Purpose, string? Subject, Guid? UserId, LlmRequest Request)
{
    // Промпт целиком — для журнала
    public string Prompt { get; } = VacancyAssessment.Serialize(Request);

    public Task<LlmResult> SendAsync(ILlmClient llm, LlmChoices choices, CancellationToken ct) =>
        llm.CompleteAsync(Request with { Purpose = Purpose, Provider = choices.For(UserId, Purpose) }, ct);

    // Провайдер не ответил. null — запрос к нему не уходил (нет ключа, пауза, лимит): такие попытки в журнал не пишутся (#113)
    public LlmCall? Failure(LlmUnavailableException e, DateTimeOffset at) =>
        e.NotSent ? null : LlmCall.Failed(Purpose, Subject, "", Prompt, e.Message, at).For(UserId);

    // Ответ модели; error — почему он не принят (не разобран, не прошёл проверку), null — принят
    public LlmCall Answer(LlmResult result, string? error, DateTimeOffset at) =>
        (error is null
            ? LlmCall.Succeeded(Purpose, Subject, result.Model, Prompt, result.Content, result.PromptTokens, result.CompletionTokens, at)
            : LlmCall.Rejected(Purpose, Subject, result.Model, Prompt, result.Content, error, result.PromptTokens, result.CompletionTokens, at))
        .For(UserId).Via(result.Connection);
}
