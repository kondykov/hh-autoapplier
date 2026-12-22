using HhAutoApplier.Application.Llm;

namespace HhAutoApplier.Application.Abstractions;

// Чьи вызовы и какие: ServerWide — все вызовы сервера, иначе только UserId
public record LlmJournalFilter(bool ServerWide, Guid? UserId, string? Purpose, string? Model, bool ErrorsOnly);

// Entries — от новых к старым; Matched — сколько свёрнутых строк подходит под фильтр всего
public record LlmJournalPage(IReadOnlyList<LlmJournal.Entry> Entries, int Matched);

// Страница журнала LLM со свёрнутыми повторами ошибок (#127, #178). Сворачивает и листает база.
// Сворачиваются ошибки без ответа внутри одной серии ошибок (её прерывает любой ответ модели): одинаковые по тексту
// без цифр («пауза до 14:44» и «до 14:49» — одно), модели и пользователю. Ошибки разных задач идут вперемешку
// («сеть» у писем, «токен» у оценки) — каждая сворачивается в свою строку.
// Отклонённые проверкой ответы и удачные вызовы — каждый своей строкой
public interface ILlmJournalPages
{
    Task<LlmJournalPage> GetAsync(LlmJournalFilter filter, int skip, int take, CancellationToken ct = default);
}
