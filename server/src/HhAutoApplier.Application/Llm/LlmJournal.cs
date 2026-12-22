using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Application.Llm;

// Журнал вызовов LLM для вкладки «LLM → Журнал» (#127): одинаковые ошибки подряд сворачиваются в одну строку
// («лимит исчерпан ×1968» с диапазоном времени) — на копии прода из ~4,4 тыс. вызовов ~3 тыс. таких повторов.
// Сворачивает база (ILlmJournalPages): журнал растёт, а странице нужны десятки строк (#178)
public static class LlmJournal
{
    public const string Ok = "ok";

    // Модель ответила, но ответ не принят: не разобран или не прошёл проверку (письмо, анкета)
    public const string Rejected = "rejected";

    // Ответа не было: лимит, сеть, провайдер
    public const string Error = "error";

    // Строка журнала без промпта и ответа: их читают по одной (GET /api/llm/calls/{id})
    public record Row(long Id, string Purpose, string Model, string? Connection, string? Error, bool HasResponse, int PromptTokens, int CompletionTokens,
        Guid? UserId, string? VacancyId, DateTimeOffset At);

    // Свёрнутая строка: последний вызов группы (Id, At), первый — Since; Count — сколько вызовов подряд
    public record Entry(Row Last, DateTimeOffset Since, int Count, IReadOnlyList<string> Purposes)
    {
        public string Outcome => OutcomeOf(Last);
    }

    public static string OutcomeOf(Row row) => row.Error is null ? Ok : row.HasResponse ? Rejected : Error;

    // Итог удачной оценки одной строкой: «подходит 82», «сомнительно 55», «не подходит 30»; остальные задачи — без итога
    public static string? Verdict(string purpose, string? response)
    {
        if (purpose != VacancyAssessment.Purpose || response is null || VacancyAssessment.Parse(response, []) is not { } a)
            return null;

        var verdict = a.Verdict switch
        {
            LlmVerdict.Fit => "подходит",
            LlmVerdict.Doubtful => "сомнительно",
            _ => "не подходит",
        };
        return $"{verdict} {a.Score}";
    }
}
